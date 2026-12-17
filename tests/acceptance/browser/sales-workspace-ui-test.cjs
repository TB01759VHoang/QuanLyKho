const { chromium } = require(process.argv[2]);
const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");
const fs = require("node:fs");

const url = process.env.QLK_SALES_TEST_URL;
const database = process.env.QLK_SALES_TEST_DATABASE;
const evidence = process.env.QLK_SALES_TEST_OUT;
const server = process.env.QLK_SALES_TEST_SERVER || "lpc:.\\SQLEXPRESS";
if (!/^QuanLyKho_Integration_SalesB_[A-Za-z0-9_]+$/.test(database || "")) throw new Error("Requires an isolated SalesB test database.");

function sql(query) {
    return execFileSync("sqlcmd", ["-S", server, "-E", "-C", "-b", "-I", "-W", "-h", "-1", "-d", database, "-Q",
        "SET NOCOUNT ON; " + query], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
}

async function run() {
    const browser = await chromium.launch({
        executablePath: process.env.QLK_EDGE_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        headless: true
    });
    const results = {};
    const errors = [];
    const record = (id, evidenceText) => {
        results[id] = evidenceText;
        fs.writeFileSync(evidence + "/results.json", JSON.stringify(results, null, 2));
        console.log(id + " PASS " + evidenceText);
    };
    try {
        const click = (page, name) => page.getByRole("button", { name, exact: true }).click();
        const link = (page, name) => page.getByRole("link", { name, exact: true }).click();
        const field = (page, name) => page.getByLabel(name, { exact: true });
        const go = (page, path) => page.goto(url + path);
        const id = page => Number(new URL(page.url()).pathname.split("/").pop());
        const form = (page, action) => page.locator('main form[action="' + action + '"], main form[action^="' + action + '/"]').evaluate(node => Object.fromEntries(new FormData(node)));
        const post = (page, path, fields) => page.request.post(url + path, { form: fields });
        const visibleText = (page, html) => page.evaluate(markup => new DOMParser().parseFromString(markup, "text/html").body.textContent, html);
        const check = (page, text) => page.getByText(text, { exact: true }).first().waitFor();
        const status = (page, value) => page.locator('main [data-status="' + value + '"]').first().waitFor();
        const denied = async (page, path) => assert.equal((await go(page, path)).status(), 403, path);
        async function signIn(username) {
            const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
            page.setDefaultTimeout(10000);
            page.on("response", res => { if (res.status() >= 500) errors.push(res.url()); });
            page.on("pageerror", err => errors.push(err.message));
            await go(page, "/Account/Login");
            await field(page, "Tên đăng nhập").fill(username);
            await field(page, "Mật khẩu").fill(process.env.QLK_TEST_PASSWORD);
            await click(page, "Đăng nhập");
            await page.getByRole("heading", { name: "Tổng quan kho", exact: true }).waitFor();
            return page;
        }
        const [sales, manager, operator, admin] = await Promise.all(
            ["sales", "manager", "operator", "admin"].map(signIn));
        const warehouseA = Number(sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'"));
        const warehouseB = Number(sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B'"));
        const sourceLocation = sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'");
        const customer = Number(sql("SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='QA-CUST'"));
        const product = Number(sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'"));
        const availabilityPath = warehouse => "/Sales/Availability?warehouseId=" + warehouse + "&productId=" + product;
        const available = async () => (await (await sales.request.get(url + availabilityPath(warehouseA))).json()).quantity;

        async function order(page, quantity, warehouse = warehouseA) {
            await go(page, "/Sales/Create");
            await field(page, "Khách hàng").selectOption(String(customer));
            await field(page, "Kho xuất").selectOption(String(warehouse));
            await field(page, "Sản phẩm dòng 1").selectOption(String(product));
            await field(page, "Số lượng dòng 1").fill(String(quantity));
            await field(page, "Đơn giá dòng 1").fill("125000");
            await click(page, "Lưu đơn bán nháp");
            assert.match(await page.locator("main h1").innerText(), /^DB-\d{8}-\d+$/);
            return id(page);
        }
        async function salesDetails(page, orderId) {
            await go(page, "/Sales/Details/" + orderId);
        }
        function stockState() {
            return sql("SELECT CONCAT(Eligible,'/',Held,'/',Available) FROM dbo.SalesAvailability WHERE WarehouseId=" + warehouseA + " AND ProductId=" + product);
        }

        sql("EXEC dbo.SetSalesReservationMode 0");
        const draft = await order(sales, 8);
        await link(sales, "Sửa đơn nháp");
        await field(sales, "Số lượng dòng 1").fill("7");
        await click(sales, "Lưu đơn bán nháp");
        assert.equal(id(sales), draft);
        assert.equal(sql("SELECT Quantity FROM dbo.SalesOrderDetails WHERE SalesOrderId=" + draft), "7.00");
        sales.once("dialog", dialog => dialog.accept());
        await click(sales, "Hủy đơn nháp");
        await status(sales, "CANCELLED");
        assert.equal(await available(), 0);
        record("B-T01", "Mã tự sinh, sửa 8 → 7 và hủy nháp; tồn giữ nguyên 0.");

        const foreign = await order(manager, 1, warehouseB);
        await denied(sales, "/Sales/Details/" + foreign);
        assert.equal((await sales.request.get(url + availabilityPath(warehouseB))).status(), 403);
        await go(sales, "/Sales/Create");
        assert.equal(await field(sales, "Kho xuất").locator('option[value="' + warehouseB + '"]').count(), 0);
        const invalidOrder = await form(sales, "/Sales/Create");
        assert.equal((await post(sales, "/Sales/Create", { ...invalidOrder, WarehouseId: warehouseB })).status(), 403);
        record("B-T02", "Đọc đơn, tra tồn và POST lập đơn kho B đều bị từ chối.");

        await denied(sales, "/Purchases");
        await denied(sales, "/Suppliers");
        await denied(sales, "/Inventory");
        await go(operator, "/Purchases/Create");
        await field(operator, "Nhà cung cấp").selectOption({ label: "QA-SUP · QA Supplier" });
        await field(operator, "Kho nhận").selectOption(String(warehouseA));
        await field(operator, "Sản phẩm dòng 1").selectOption(String(product));
        await field(operator, "Số lượng dòng 1").fill("10");
        await field(operator, "Đơn giá dòng 1").fill("74000");
        await click(operator, "Lưu đơn nháp");
        const purchasePath = new URL(operator.url()).pathname;
        await go(manager, purchasePath);
        await click(manager, "Duyệt đơn mua");
        await link(manager, "Lập phiếu nhập");
        await field(manager, "Số nhận dòng 1").fill("10");
        await field(manager, "Vị trí dòng 1").selectOption({ label: "QA-A1" });
        await click(manager, "Lưu phiếu chờ kiểm");
        const importId = id(manager);
        await click(manager, "Điền tất cả đạt");
        await click(manager, "Lưu biên bản kiểm");
        await click(manager, "Xác nhận chốt nhập");
        await status(manager, "COMPLETED");
        assert.equal(await available(), 10);
        await salesDetails(sales, draft);
        await sales.getByRole("columnheader", { name: "Đơn giá" }).waitFor();
        await check(sales, "125000.00");
        record("B-T03", "Kinh doanh có giá bán và bị chặn mua/NCC/tồn chi tiết; kho lập mua, quản lý nhập 10.");

        const legacy = await order(sales, 8);
        const token = await sales.locator('input[name="__RequestVerificationToken"]').first().inputValue();
        for (const path of ["/Sales/Approve/" + legacy, "/Exports/Post/1", "/Deliveries/Status/1"])
            assert.equal((await post(sales, path, { __RequestVerificationToken: token })).status(), 403, path);
        await salesDetails(manager, legacy);
        const staleApproval = await form(manager, "/Sales/Approve");
        await link(sales, "Sửa đơn nháp");
        const staleDraft = await form(sales, "/Sales/Edit");
        await field(sales, "Đơn giá dòng 1").fill("126000");
        await click(sales, "Lưu đơn bán nháp");
        const conflicting = await post(sales, "/Sales/Edit/" + legacy, { ...staleDraft, "Lines[0].UnitPrice": "1" });
        assert.match(await visibleText(sales, await conflicting.text()), /phiên khác/);
        const approval = await post(manager, "/Sales/Approve/" + legacy, staleApproval);
        assert.match(await visibleText(manager, await approval.text()), /đã thay đổi/);
        await salesDetails(manager, legacy);
        await click(manager, "Duyệt đơn bán");
        await status(manager, "APPROVED");
        await manager.locator("main strong").getByText("manager", { exact: true }).waitFor();
        record("B-T04", "Kinh doanh bị chặn duyệt/chốt xuất/ghi giao; quản lý duyệt và lưu tài khoản.");
        record("B-T06", "Máy chủ chặn phiên sửa và lượt duyệt có phiên bản cũ.");

        async function exportUnits(orderId, units) {
            await salesDetails(operator, orderId);
            await link(operator, "Lập phiếu xuất");
            await field(operator, "Số xuất dòng 1").fill(String(units));
            await field(operator, "Ô nguồn dòng 1").selectOption(sourceLocation);
            await click(operator, "Lưu phiếu chờ chốt");
            const exportId = id(operator);
            await go(manager, "/Exports/Details/" + exportId);
            const posting = await form(manager, "/Exports/Post");
            await click(manager, "Xác nhận chốt xuất");
            await status(manager, "COMPLETED");
            return { exportId, posting };
        }
        async function deliver(exportId, qty) {
            await go(operator, "/Exports/Details/" + exportId);
            await link(operator, "Lập đợt giao");
            await operator.locator('#Method').selectOption('CARRIER');
  await operator.locator('#Carrier').fill('Vận chuyển QA');
  await operator.locator('#Phone').fill('0900000011');
  await operator.locator('#Planned').fill(new Date(Date.now()+172800000).toISOString().slice(0,16));
            await field(operator, "Địa chỉ giao").fill("Khu thương mại Long Biên, Hà Nội");
            await field(operator, "Số giao dòng 1").fill(String(qty));
            await click(operator, "Xác nhận đợt giao");
            const code = await operator.getByRole("heading", { name: /^GH-/ }).first().innerText();
            await click(operator, "Xác nhận bàn giao " + code);
            await operator.getByLabel('Người nhận hoặc số biên bản').fill('Biên nhận QA');
            await click(operator, "Đã giao " + code);
        }
        const firstExport = await exportUnits(legacy, 5);
        await deliver(firstExport.exportId, 2);
        await deliver(firstExport.exportId, 3);
        await salesDetails(sales, legacy);
        assert.deepEqual(await sales.locator("tbody tr td").allTextContents(), ["8.00", "126000.00", "5.00", "0.00", "0.00", "3.00", "5.00"]);
        assert.equal(await sales.locator("main [data-status=DELIVERED]").count(), 2);
        for (const width of [1366, 1440, 1920]) {
            await sales.setViewportSize({ width, height: 1000 });
            assert.ok(await sales.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), "Desktop layout at " + width);
        }
        await sales.setViewportSize({ width: 1440, height: 1000 });
        await sales.screenshot({ path: evidence + "/sales-order-desktop.png", fullPage: true });
        record("B-T05", "Đặt 8, xuất 5, giao 2 + 3, còn xuất 3 và giữ giá 126000.");

        const stranded = await order(manager, 1, warehouseB);
        await click(manager, "Duyệt đơn bán");
        await status(manager, "APPROVED");
        assert.throws(() => sql("EXEC dbo.SetSalesReservationMode 1"), error => /51120/.test(String(error.stdout) + String(error.stderr)));
        assert.equal(sql("SELECT Mode FROM dbo.SalesReservationSettings"), "0");
        assert.equal(sql("SELECT COUNT(*) FROM dbo.SalesReservations"), "0");
        // Reconcile only after the old order without inventory has been resolved.
        await cancelOutstanding(stranded, "Kho B chưa có hàng");
        sql("EXEC dbo.SetSalesReservationMode 1");
        assert.equal(stockState(), "5.00/3.00/2.00");
        const role = "r.RoleName=N'Nhân viên kinh doanh'";
        sql("DELETE ur FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.RoleId=ur.RoleId JOIN dbo.Users u ON u.UserId=ur.UserId WHERE u.UserName='sales' AND " + role);
        await denied(sales, "/Sales");
        sql("INSERT dbo.UserRoles SELECT u.UserId,r.RoleId FROM dbo.Users u CROSS JOIN dbo.Roles r WHERE u.UserName='sales' AND " + role);
        await salesDetails(sales, legacy);
        assert.equal(await available(), 2);
        record("B-T10", "Đơn mở giữ bù đúng 3 và thu hồi/cấp lại quyền có hiệu lực ngay trên cookie hiện có.");

        async function cancelOutstanding(orderId, reason) {
            await salesDetails(manager, orderId);
            await manager.locator("summary").filter({ hasText: "Hủy phần chưa xuất" }).click();
            await field(manager, "Lý do hủy phần chưa xuất").fill(reason);
            const data = await form(manager, "/Sales/Release");
            await click(manager, "Xác nhận hủy phần chưa xuất");
            await status(manager, "CANCELLED");
            return data;
        }
        await cancelOutstanding(legacy, "Khách xác nhận nhận 5");
        // For the competing approvals, import another five from a separate purchase.
        await go(operator, "/Purchases/Create");
        await field(operator, "Nhà cung cấp").selectOption({ label: "QA-SUP · QA Supplier" });
        await field(operator, "Kho nhận").selectOption(String(warehouseA));
        await field(operator, "Sản phẩm dòng 1").selectOption(String(product));
        await field(operator, "Số lượng dòng 1").fill("5");
        await field(operator, "Đơn giá dòng 1").fill("74000");
        await click(operator, "Lưu đơn nháp");
        await go(manager, new URL(operator.url()).pathname);
        await click(manager, "Duyệt đơn mua");
        await link(manager, "Lập phiếu nhập");
        await field(manager, "Số nhận dòng 1").fill("5");
        await field(manager, "Vị trí dòng 1").selectOption({ label: "QA-A1" });
        await click(manager, "Lưu phiếu chờ kiểm");
        await click(manager, "Điền tất cả đạt");
        await click(manager, "Lưu biên bản kiểm");
        await click(manager, "Xác nhận chốt nhập");
        await status(manager, "COMPLETED");

        const draftA = await order(sales, 8);
        const draftB = await order(sales, 8);
        await salesDetails(manager, draftA);
        const dataA = await form(manager, "/Sales/Approve");
        await salesDetails(manager, draftB);
        const dataB = await form(manager, "/Sales/Approve");
        const competing = await Promise.all([post(manager, "/Sales/Approve/" + draftA, dataA),
            post(manager, "/Sales/Approve/" + draftB, dataB)]);
        const outcomes = await Promise.all(competing.map(async r => visibleText(manager, await r.text())));
        assert.ok(outcomes.some(message => message.includes("Không đủ hàng")));
        const winner = Number(sql("SELECT SalesOrderId FROM dbo.SalesOrders WHERE Status='APPROVED' AND SalesOrderId IN (" + draftA + "," + draftB + ")"));
        assert.ok([draftA, draftB].includes(winner));
        assert.equal(stockState(), "10.00/8.00/2.00");
        record("B-T07", "Hai yêu cầu duyệt đồng thời 8 + 8. Chỉ một đơn được giữ 8 khi tồn 10.");

        async function blocked(button, page) {
            await click(page, button);
            await check(page, "Nghiệp vụ này sẽ giảm tồn xuống dưới lượng đã giữ cho đơn bán. Quản lý cần xử lý phần cam kết trước khi ghi sổ.");
            assert.equal(stockState(), "10.00/8.00/2.00");
        }
        await go(manager, "/Returns/Create?kind=supplier&sourceId=" + importId);
        await field(manager, "Số trả dòng 1").fill("3");
        await field(manager, "Ô trả dòng 1").selectOption({ label: "QA-A1" });
        await click(manager, "Lưu phiếu trả");
        const returnHeading = await manager.locator("main h1").innerText();
        assert.match(returnHeading, /^TN-/);
        await blocked("Xác nhận chốt trả", manager);
        await go(manager, "/Transfers/Create?fromWarehouseId=" + warehouseA + "&toWarehouseId=" + warehouseB);
        const source = field(manager, "SKU nguồn dòng 1");
        await source.selectOption(await source.locator("option").filter({ hasText: "QA-PROD / QA-A1" }).getAttribute("value"));
        await field(manager, "Ô đích dòng 1").selectOption({ label: "QA-B1" });
        await field(manager, "Số chuyển dòng 1").fill("3");
        await click(manager, "Lưu phiếu chuyển");
        await blocked("Xác nhận xuất kho nguồn", manager);
        await go(admin, "/Counts/Create?warehouseId=" + warehouseA);
        for (const row of await admin.locator("tbody tr").all()) {
            const current = Number(await row.locator("td").nth(2).innerText());
            await row.getByRole("spinbutton").fill(String(Math.max(0, current - 3)));
        }
        await click(admin, "Lưu phiên kiểm kê");
        await field(admin, "Lý do duyệt").fill("Kiểm kê phát hiện thiếu 3");
        await click(admin, "Duyệt kiểm kê");
        await blocked("Xác nhận chốt kiểm kê", admin);
        await status(admin, "APPROVED");
        record("B-T09", "Chuyển kho, trả NCC và ghi giảm kiểm kê cùng bị chặn. Phiên kiểm kê giữ số đã đếm.");

        assert.throws(() => sql("EXEC dbo.SetSalesReservationMode 0"), error => /51125/.test(String(error.stdout) + String(error.stderr)));
        sql("EXEC dbo.SetSalesReservationMode 2");
        const loser = winner === draftA ? draftB : draftA;
        await salesDetails(manager, loser);
        await click(manager, "Duyệt đơn bán");
        await check(manager, "Kho đang tạm dừng duyệt đơn bán mới.");
        assert.equal(stockState(), "10.00/8.00/2.00");
        const exportPart = await exportUnits(winner, 3);
        await post(manager, "/Exports/Post/" + exportPart.exportId, exportPart.posting);
        assert.equal(stockState(), "7.00/5.00/2.00");
        const releaseForm = await cancelOutstanding(winner, "Khách chỉ lấy ba sản phẩm");
        await post(manager, "/Sales/Release/" + winner, releaseForm);
        assert.equal(stockState(), "7.00/0.00/7.00");
        await salesDetails(sales, winner);
        assert.deepEqual(await sales.locator("tbody tr td").allTextContents(), ["8.00", "125000.00", "3.00", "0.00", "5.00", "0.00", "0.00"]);
        sql("EXEC dbo.SetSalesReservationMode 1");
        record("B-T08", "Xuất 3, gửi lại giữ 5; hủy và gửi lại kết thúc với tồn 7, giữ 0, hủy 5, đã xuất 3.");
        assert.deepEqual(errors, []);
    } finally {
        await browser.close();
    }
}
run().catch(error => { console.error(error); process.exitCode = 1; });

