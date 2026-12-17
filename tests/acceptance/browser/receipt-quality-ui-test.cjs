const { chromium } = require(process.argv[2]);
const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");

const root = process.env.QLK_SALES_TEST_URL;
const database = process.env.QLK_SALES_TEST_DATABASE;
const server = process.env.QLK_SALES_TEST_SERVER || "lpc:.\\SQLEXPRESS";
if (!root || !/^QuanLyKho_Integration_SalesB_[A-Za-z0-9_]+$/.test(database || "")) {
    throw new Error("Run on an isolated SalesB test database.");
}

function sql(query) {
    return execFileSync("sqlcmd", ["-S", server, "-E", "-C", "-b", "-W", "-h", "-1", "-d", database, "-Q",
        "SET NOCOUNT ON; " + query], { encoding: "utf8" }).trim();
}

(async () => {
    const browser = await chromium.launch({
        executablePath: process.env.QLK_EDGE_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        headless: true
    });
    try {
        const go = (page, path) => page.goto(root + path);
        const field = (page, name) => page.getByLabel(name, { exact: true });
        const click = (page, type, name) => page.getByRole(type, { name, exact: true }).click();
        const completed = page => page.locator("main [data-status=COMPLETED]").first().waitFor();
        async function login(name) {
            const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
            page.setDefaultTimeout(10000);
            await go(page, "/Account/Login");
            await field(page, "Tên đăng nhập").fill(name);
            await field(page, "Mật khẩu").fill(process.env.QLK_TEST_PASSWORD);
            await click(page, "button", "Đăng nhập");
            await page.locator(".account-summary strong").getByText(name, { exact: true }).waitFor();
            return page;
        }


        const [manager, operator] = await Promise.all(["manager", "operator"].map(login));
        const warehouse = sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'");
        const location = sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'");
        const quarantine = sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A-Q'");
        const productName = "Giấy in · kiểm hàng " + Date.now();
        await go(manager, "/Products/Edit");
        await field(manager, "Tên sản phẩm").fill(productName);
        await field(manager, "Nguồn hàng").selectOption("DOMESTIC");
        await field(manager, "Danh mục").selectOption({ index: 1 });
        await field(manager, "Đơn vị cơ sở").selectOption({ label: "Tệp (400 tờ)" });
        await field(manager, "Giá niêm yết").fill("100000");
        await click(manager, "button", "Lưu sản phẩm");
        const code = new URL(manager.url()).searchParams.get("search");
        assert.match(code, /^SP-\d+$/);
        const productId = sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='" + code + "'");

        await go(manager, "/Purchases/Create");
        await field(manager, "Nhà cung cấp").selectOption({ index: 1 });
        await field(manager, "Kho nhận").selectOption(warehouse);
        await field(manager, "Sản phẩm dòng 1").selectOption(productId);
        await field(manager, "Số lượng dòng 1").fill("100");
        await field(manager, "Đơn giá dòng 1").fill("20000");
        await click(manager, "button", "Lưu đơn nháp");
        const order = new URL(manager.url()).pathname;
        await click(manager, "button", "Duyệt đơn mua");
        async function receive(quantity) {
            await click(manager, "link", "Lập phiếu nhập");
            await field(manager, "Số nhận dòng 1").fill(String(quantity));
            await field(manager, "Vị trí dòng 1").selectOption(location);
            await click(manager, "button", "Lưu phiếu chờ kiểm");
        }
        await receive(100);
        const receipt = new URL(manager.url()).pathname;
        assert.match(receipt, /Imports\/Details\/\d+/);
        await go(operator, receipt);
        await field(operator, "Đạt dòng 1").fill("96");
        await field(operator, "Lỗi dòng 1").fill("4");
        await click(operator, "button", "Lưu biên bản kiểm");
        await operator.getByText("Hàng lỗi cần chọn ô cách ly", { exact:false }).waitFor();
        await field(operator, "Đạt dòng 1").fill("96");
        await field(operator, "Lỗi dòng 1").fill("4");
        await field(operator, "Ô cách ly dòng 1").selectOption(quarantine);
        await click(operator, "button", "Lưu biên bản kiểm");
        await operator.getByText("Đã lưu biên bản kiểm hàng.", { exact:true }).waitFor();
        await go(manager, receipt);
        await click(manager, "button", "Xác nhận chốt nhập");
        await completed(manager);
        const balance = locationId => Number(sql("SELECT Quantity FROM dbo.Stock WHERE LocationId=" + locationId + " AND ProductId=" + productId));
        assert.equal(balance(location), 96);
        assert.equal(balance(quarantine), 4);
        assert.equal(Number(sql("SELECT Available FROM dbo.SalesAvailability WHERE ProductId=" + productId + " AND WarehouseId=" + warehouse)), 96);
        console.log("QC01 Thiếu ô cách ly bị chặn. Ghi sổ 96 đạt và 4 cách ly, tồn bán được chỉ 96.");

        await click(manager, "link", "Trả nhà cung cấp từ phiếu này");
        assert.equal(await field(manager, "Ô trả dòng 1").locator("option[value='" + location + "']").count(), 0);
        await field(manager, "Ô trả dòng 1").selectOption(quarantine);
        await field(manager, "Số trả dòng 1").fill("5");
        await click(manager, "button", "Lưu phiếu trả");
        await manager.getByText("số lượng trong phần còn được trả", { exact:false }).waitFor();
        await field(manager, "Số trả dòng 1").fill("4");
        await click(manager, "button", "Lưu phiếu trả");
        await click(manager, "button", "Xác nhận chốt trả");
        await completed(manager);
        assert.equal(balance(location), 96);
        assert.equal(balance(quarantine), 0);
        console.log("QC02 Chỉ trả từ ô cách ly và không vượt 4 hàng lỗi, tồn bán vẫn 96.");

        await go(manager, order);
        await receive(4);
        await click(manager, "button", "Điền tất cả đạt");
        await click(manager, "button", "Lưu biên bản kiểm");
        await click(manager, "button", "Xác nhận chốt nhập");
        await completed(manager);
        assert.equal(balance(location), 100);
        await go(manager, order);
        assert.equal(await manager.getByRole("link", { name:"Lập phiếu nhập", exact:true }).count(), 0);
        console.log("QC03 Nhận 4 hàng thay từ đơn mua gốc, đủ 100 đạt và biến động có liên kết.");
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });

