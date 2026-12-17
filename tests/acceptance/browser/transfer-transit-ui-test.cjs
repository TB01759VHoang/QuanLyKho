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


        const [manager, source, destination, sales] = await Promise.all(["manager", "operator", "operator-b", "sales"].map(login));
        const sourceId = sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'");
        const destId = sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B'");

        await go(manager, "/Products/Edit");
        await field(manager, "Tên sản phẩm").fill("Bìa hồ sơ · kiểm chuyển " + Date.now());
        await field(manager, "Nguồn hàng").selectOption("DOMESTIC");
        await field(manager, "Danh mục").selectOption({ index:1 });
        await field(manager, "Đơn vị cơ sở").selectOption({ index:1 });
        await field(manager, "Giá niêm yết").fill("50000");
        await click(manager, "button", "Lưu sản phẩm");
        const productCode = new URL(manager.url()).searchParams.get("search");
        assert.match(productCode, /^SP-\d+$/);
        const productId = sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='" + productCode + "'");
        await go(manager, "/Purchases/Create");
        await field(manager, "Nhà cung cấp").selectOption({ index:1 });
        await field(manager, "Kho nhận").selectOption(sourceId);
        await field(manager, "Sản phẩm dòng 1").selectOption(productId);
        await field(manager, "Số lượng dòng 1").fill("20");
        await field(manager, "Đơn giá dòng 1").fill("20000");
        await click(manager, "button", "Lưu đơn nháp");
        await click(manager, "button", "Duyệt đơn mua");
        await click(manager, "link", "Lập phiếu nhập");
        await field(manager, "Số nhận dòng 1").fill("20");
        await field(manager, "Vị trí dòng 1").selectOption({ label:"QA-A1" });
        await click(manager, "button", "Lưu phiếu chờ kiểm");
        await click(manager, "button", "Điền tất cả đạt");
        await click(manager, "button", "Lưu biên bản kiểm");
        await click(manager, "button", "Xác nhận chốt nhập");
        await completed(manager);
        const stock = code => Number(sql("SELECT Quantity FROM dbo.Stock WHERE ProductId=" + productId +
            " AND LocationId=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='" + code + "')"));
        const startSource = stock("QA-A1");
        const startDest = stock("QA-B1");
        async function createTransfer(quantity) {
            await go(manager, "/Transfers/Create?fromWarehouseId=" + sourceId + "&toWarehouseId=" + destId);
            const sku = field(manager, "SKU nguồn dòng 1");
            const option = await sku.locator("option").filter({ hasText:productCode + " / QA-A1" }).getAttribute("value");
            await sku.selectOption(option);
            await field(manager, "Ô đích dòng 1").selectOption({ label:"QA-B1" });
            await field(manager, "Số chuyển dòng 1").fill(String(quantity));
            await click(manager, "button", "Lưu phiếu chuyển");
            const path = new URL(manager.url()).pathname;
            assert.match(path, /^\/Transfers\/Details\/\d+$/);
            return path;
        }
        const path = await createTransfer(10);
        assert.equal((await go(sales, path)).status(), 403);
        assert.equal((await go(destination, path)).status(), 200);
        assert.equal(await destination.getByRole("button", { name:"Xác nhận xuất kho nguồn" }).count(), 0);
        assert.equal(await destination.getByRole("button", { name:"Ghi nhận đợt nhận" }).count(), 0);
        const transferId = Number(path.split("/").at(-1));
        const detailId = sql("SELECT TransferDetailId FROM dbo.StockTransferDetails WHERE TransferId=" + transferId);
        const token = await destination.locator('input[name=__RequestVerificationToken]').first().inputValue();
        const randomId = require("node:crypto").randomUUID;
        const text = async response => (await response.text()).replace(/&#x([a-f0-9]+);/gi, (_,hex) => String.fromCodePoint(parseInt(hex,16)));
        const early = await destination.request.post(root + "/Transfers/Receive/" + transferId, { form: {
            requestId:randomId(), __RequestVerificationToken:token, "Lines[0].LineId":detailId, "Lines[0].Quantity":"1" } });
        const earlyPage = await text(early);
        assert.ok(earlyPage.includes("Chứng từ chưa sẵn sàng để chốt."), `${early.status()} ${earlyPage.match(/<li>[^<]+<\/li>/g)?.slice(-3)}`);
        await go(source, path);
        await click(source, "button", "Xác nhận xuất kho nguồn");
        await source.locator("main [data-status=IN_TRANSIT]").waitFor();
        assert.equal(stock("QA-A1"), startSource - 10);
        assert.equal(stock("QA-B1"), startDest);
        assert.equal(await source.locator("[data-transfer-pending]").innerText(), "10");
        assert.equal(await source.getByRole("button", { name:"Ghi nhận đợt nhận" }).count(), 0);
        console.log("CK01 Kho nguồn xuất 10. Kho đích chưa tăng tồn, có 10 đang vận chuyển. Quyền xác nhận theo từng kho.");

        await go(destination, path);
        await field(destination, "Số nhận dòng 1").fill("9");
        await click(destination, "button", "Ghi nhận đợt nhận");
        await destination.getByText("Nhập lý do khi nhận thiếu hoặc xác nhận thất lạc.", { exact:true }).waitFor();
        const receiptForm = destination.locator('form[action*="/Transfers/Receive/"]');
        const requestId = await receiptForm.locator('input[name=requestId]').inputValue();
        const antiForgery = await receiptForm.locator('input[name=__RequestVerificationToken]').inputValue();
        await field(destination, "Số nhận dòng 1").fill("9");
        await field(destination, "Ghi chú đối chiếu").fill("Còn một thùng đang đối chiếu với tài xế.");
        await click(destination, "button", "Ghi nhận đợt nhận");
        await destination.getByText("Đã ghi nhận đợt nhận chuyển kho.", { exact:true }).waitFor();
        assert.equal(await destination.locator("[data-transfer-received]").innerText(), "9");
        assert.equal(await destination.locator("[data-transfer-pending]").innerText(), "1");
        assert.equal(stock("QA-B1"), startDest + 9);
        const repeat = await destination.request.post(root + "/Transfers/Receive/" + transferId, { form: {
            requestId, __RequestVerificationToken:antiForgery, Note:"Còn một thùng đang đối chiếu với tài xế.",
            "Lines[0].LineId":detailId, "Lines[0].Quantity":"9" } });
        assert.equal(repeat.status(), 200);
        assert.equal(stock("QA-B1"), startDest + 9);
        console.log("CK02 Kho đích nhận 9, còn 1 trên đường. Lý do bắt buộc, gửi lại mã yêu cầu không cộng trùng.");

        const excess = await destination.request.post(root + "/Transfers/Receive/" + transferId, { form: {
            requestId:randomId(), __RequestVerificationToken:antiForgery, Note:"Vượt phần còn lại",
            "Lines[0].LineId":detailId, "Lines[0].Quantity":"2" } });
        assert.ok((await text(excess)).includes("Số nhận hoặc thất lạc vượt phần đang vận chuyển"));
        await go(destination, "/Transfers?status=IN_TRANSIT");
        assert.equal(await destination.locator("a[href='" + path + "']").count(), 1);
        await go(destination, path);
        await field(destination, "Số nhận dòng 1").fill("1");
        await click(destination, "button", "Ghi nhận đợt nhận");
        await completed(destination);
        assert.equal(stock("QA-B1"), startDest + 10);
        assert.equal(await destination.locator("[data-transfer-pending]").innerText(), "0");
        await go(destination, "/Inventory/History");
        assert.ok(await destination.locator("a[href='" + path + "']").count() >= 2);
        console.log("CK03 Chặn nhận vượt, nhận nốt 1 thì hoàn tất, lịch sử tồn có hai bút toán kho đích cùng chứng từ.");

        const loss = await createTransfer(1);
        await go(source, loss);
        await click(source, "button", "Xác nhận xuất kho nguồn");
        await source.locator("main [data-status=IN_TRANSIT]").waitFor();
        await go(destination, loss);
        assert.equal(await field(destination, "Số thất lạc dòng 1").count(), 0);
        await go(manager, loss);
        await field(manager, "Số thất lạc dòng 1").fill("1");
        await field(manager, "Ghi chú đối chiếu").fill("Biên bản bàn giao xác nhận thiếu một đơn vị.");
        await click(manager, "button", "Ghi nhận đợt nhận");
        await completed(manager);
        assert.equal(stock("QA-A1"), startSource - 11);
        assert.equal(stock("QA-B1"), startDest + 10);
        assert.equal(await manager.locator("[data-transfer-pending]").innerText(), "0");
        assert.equal(await manager.getByText("Biên bản bàn giao xác nhận thiếu một đơn vị.", { exact:true }).count(), 1);
        console.log("CK04 Quản lý hai kho xác nhận thất lạc có biên bản, phần này không cộng vào tồn đích.");
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });

