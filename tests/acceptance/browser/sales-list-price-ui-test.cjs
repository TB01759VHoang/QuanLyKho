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

        const [sales, manager, operator, other] = await Promise.all(
            ["sales", "manager", "operator", "operator-b"].map(login));
        const warehouse = sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'");
        const location = sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'");
        const productName = "Giấy A4 · tệp 400 tờ " + Date.now();

        assert.equal((await go(operator, "/Products/Edit")).status(), 403);
        assert.equal((await go(manager, "/Products/Edit")).status(), 200);
        await field(manager, "Tên sản phẩm").fill(productName);
        await field(manager, "Nguồn hàng").selectOption("DOMESTIC");
        await field(manager, "Danh mục").selectOption({ index: 1 });
        const unit = await field(manager, "Đơn vị cơ sở").selectOption({ label: "Tệp (400 tờ)" });
        assert.equal(unit.length, 1);
        await field(manager, "Giá niêm yết").fill("100000");
        await click(manager, "button", "Lưu sản phẩm");
        const code = new URL(manager.url()).searchParams.get("search");
        assert.match(code, /^SP-\d+$/);
        const productId = sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='" + code + "'");
        await manager.getByText("100.000 đ", { exact: true }).waitFor();

        await go(manager, "/Purchases/Create");
        await field(manager, "Nhà cung cấp").selectOption({ index: 1 });
        await field(manager, "Kho nhận").selectOption(warehouse);
        await field(manager, "Sản phẩm dòng 1").selectOption(productId);
        await field(manager, "Số lượng dòng 1").fill("10");
        await field(manager, "Đơn giá dòng 1").fill("20000");
        await click(manager, "button", "Lưu đơn nháp");
        await click(manager, "button", "Duyệt đơn mua");
        await click(manager, "link", "Lập phiếu nhập");
        await field(manager, "Số nhận dòng 1").fill("10");
        await field(manager, "Vị trí dòng 1").selectOption(location);
        await click(manager, "button", "Lưu phiếu chờ kiểm");
        await click(manager, "button", "Điền tất cả đạt");
        await click(manager, "button", "Lưu biên bản kiểm");
        await click(manager, "button", "Xác nhận chốt nhập");
        await completed(manager);
        assert.equal(sql("SELECT UnitCost FROM dbo.ImportDetails WHERE ProductId=" + productId), "20000.00");

        await go(sales, "/Sales/Create");
        await field(sales, "Khách hàng").selectOption({ index: 1 });
        await field(sales, "Kho xuất").selectOption(warehouse);
        await field(sales, "Sản phẩm dòng 1").selectOption(productId);
        assert.equal(Number(await field(sales, "Đơn giá dòng 1").inputValue()), 100000);
        await field(sales, "Số lượng dòng 1").fill("10");
        await click(sales, "button", "Lưu đơn bán nháp");
        const orderPath = new URL(sales.url()).pathname;
        assert.match(orderPath, /Sales\/Details\/\d+/);
        await go(manager, orderPath);
        await click(manager, "button", "Duyệt đơn bán");
        await manager.locator("main [data-status=APPROVED]").waitFor();

        await go(manager, "/Products/Edit/" + productId);
        await field(manager, "Giá niêm yết").fill("120000");
        await click(manager, "button", "Lưu sản phẩm");
        await manager.getByText("120.000 đ", { exact: true }).waitFor();

        for (const [quantity, amount] of [[4, "400.000 đ"], [6, "600.000 đ"]]) {
            await go(operator, orderPath);
            await click(operator, "link", "Lập phiếu xuất");
            await field(operator, "Số xuất dòng 1").fill(String(quantity));
            await field(operator, "Ô nguồn dòng 1").selectOption(location);
            await click(operator, "button", "Lưu phiếu chờ chốt");
            const exportPath = new URL(operator.url()).pathname;
            const billPath = exportPath.replace("/Details/", "/Bill/");
            assert.equal((await go(sales, billPath)).status(), 409);
            await go(manager, exportPath);
            await click(manager, "button", "Xác nhận chốt xuất");
            await completed(manager);
            await go(sales, exportPath);
            await click(sales, "link", "Phiếu tính tiền");
            await sales.getByRole("heading", { name: "Phiếu tính tiền bán hàng" }).waitFor();
            const amounts = await sales.locator("tbody tr td").allTextContents();
            assert.deepEqual(amounts, ["Tệp (400 tờ)", String(quantity), "100.000 đ", amount]);
            assert.equal(await sales.locator("[data-bill-total]").innerText(), amount);
            assert.equal((await go(other, billPath)).status(), 403);
        }
        await go(sales, "/Sales/Create");
        await field(sales, "Sản phẩm dòng 1").selectOption(productId);
        assert.equal(Number(await field(sales, "Đơn giá dòng 1").inputValue()), 120000);
        console.log("Price flow passed: cost 20,000; listed 100,000; archived bills 400,000 + 600,000; next order 120,000.");
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });

