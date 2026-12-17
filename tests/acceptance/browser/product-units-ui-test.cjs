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


        const [admin, manager, sales, operator] = await Promise.all(["admin", "manager", "sales", "operator"].map(login));
        const warehouse = sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'");
        const location = sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'");
        const unit = sql("SELECT TOP 1 UnitId FROM dbo.Units WHERE UnitName<>N'Tệp (400 tờ)' ORDER BY UnitId");
        const toggle = async enabled => {
            await go(admin, "/Operations");
            await field(admin, "Bật đa đơn vị tính").setChecked(enabled);
            await click(admin, "button", "Lưu chế độ đa đơn vị");
            assert.equal(await field(admin, "Bật đa đơn vị tính").isChecked(), enabled);
        };
        await toggle(false);
        assert.equal((await go(manager, "/Operations")).status(), 403);
        assert.equal(await field(sales, "Đơn vị dòng 1").count(), 0);
        await go(manager, "/Products/Edit");
        await field(manager, "Tên sản phẩm").fill("Giấy A4 · quy đổi " + Date.now());
        await field(manager, "Nguồn hàng").selectOption("DOMESTIC");
        await field(manager, "Danh mục").selectOption({ index: 1 });
        await field(manager, "Đơn vị cơ sở").selectOption({ label: "Tệp (400 tờ)" });
        await field(manager, "Giá niêm yết").fill("100000");
        await click(manager, "button", "Lưu sản phẩm");
        const code = new URL(manager.url()).searchParams.get("search");
        assert.match(code, /^SP-\d+$/);
        const productId = sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='" + code + "'");
        await toggle(true);
        await go(manager, "/Products/Units/" + productId);
        await field(manager, "Đơn vị bổ sung").selectOption(unit);
        const label = await manager.locator("#unit-new option:checked").innerText();
        await manager.locator("#factor-new").fill("5");
        await manager.locator("#price-new").fill("450000");
        await manager.locator('input[name=canSell]').check();
        await click(manager, "button", "Thêm đơn vị");
        await manager.getByText("Đã lưu đơn vị và hệ số.", { exact:true }).waitFor();
        console.log("DV01 Công tắc do quản trị bật, quản lý cấu hình hệ số 5 và giá 450.000 đ theo SKU.");

        await go(manager, "/Purchases/Create");
        await field(manager, "Nhà cung cấp").selectOption({ index: 1 });
        await field(manager, "Kho nhận").selectOption(warehouse);
        await field(manager, "Sản phẩm dòng 1").selectOption(productId);
        await field(manager, "Đơn vị dòng 1").selectOption(unit);
        await field(manager, "Số lượng dòng 1").fill("2");
        await field(manager, "Đơn giá dòng 1").fill("90000");
        await click(manager, "button", "Lưu đơn nháp");
        await click(manager, "button", "Duyệt đơn mua");
        await click(manager, "link", "Lập phiếu nhập");
        await field(manager, "Số nhận dòng 1").fill("2");
        await field(manager, "Vị trí dòng 1").selectOption(location);
        await click(manager, "button", "Lưu phiếu chờ kiểm");
        await click(manager, "button", "Điền tất cả đạt");
        await click(manager, "button", "Lưu biên bản kiểm");
        await click(manager, "button", "Xác nhận chốt nhập");
        await completed(manager);
        const qty = () => Number(sql("SELECT Quantity FROM dbo.Stock WHERE LocationId=" + location + " AND ProductId=" + productId));
        assert.equal(qty(), 10);
        console.log("DV02 Mua và nhập 2 đơn vị bổ sung, kho ghi nhận đúng 10 đơn vị cơ sở.");

        async function sale(quantity, alternative) {
            await go(sales, "/Sales/Create");
            await field(sales, "Khách hàng").selectOption({ index: 1 });
            await field(sales, "Kho xuất").selectOption(warehouse);
            await field(sales, "Sản phẩm dòng 1").selectOption(productId);
            if (alternative) await field(sales, "Đơn vị dòng 1").selectOption(unit);
            assert.equal(Number(await field(sales, "Đơn giá dòng 1").inputValue()), alternative ? 450000 : 100000);
            await field(sales, "Số lượng dòng 1").fill(String(quantity));
            await click(sales, "button", "Lưu đơn bán nháp");
            const orderPath = new URL(sales.url()).pathname;
            assert.match(orderPath, /Sales\/Details\/\d+/);
            return orderPath;
        }
        async function send(orderPath, quantity, expected) {
            await go(manager, orderPath);
            await click(manager, "button", "Duyệt đơn bán");
            await manager.locator("main [data-status=APPROVED]").waitFor();
            await go(operator, orderPath);
            await click(operator, "link", "Lập phiếu xuất");
            await field(operator, "Số xuất dòng 1").fill(String(quantity));
            await field(operator, "Ô nguồn dòng 1").selectOption(location);
            await click(operator, "button", "Lưu phiếu chờ chốt");
            const path = new URL(operator.url()).pathname;
            await go(manager, path);
            await click(manager, "button", "Xác nhận chốt xuất");
            await completed(manager);
            await go(sales, path.replace("/Details/", "/Bill/"));
            assert.deepEqual(await sales.locator("tbody tr td").allTextContents(), [expected[0], String(quantity), ...expected.slice(1)]);
            assert.equal(await sales.locator("[data-bill-total]").innerText(), expected[2]);
        }
        await send(await sale(3, false), 3, ["Tệp (400 tờ)", "100.000 đ", "300.000 đ"]);
        assert.equal(qty(), 7);
        console.log("DV03 Bán 3 tệp × 100.000 đ, thành tiền 300.000 đ và tồn còn 7.");
        const pending = await sale(1, true);
        await toggle(false);
        await go(sales, "/Sales/Create");
        await field(sales, "Sản phẩm dòng 1").selectOption(productId);
        assert.equal(await field(sales, "Đơn vị dòng 1").count(), 0);
        await send(pending, 1, [label, "450.000 đ", "450.000 đ"]);
        assert.equal(qty(), 2);
        console.log("DV04 Tắt chế độ, đơn mới chỉ dùng đơn vị cơ sở, đơn cũ giữ hệ số 5 và giá 450.000 đ.");
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });

