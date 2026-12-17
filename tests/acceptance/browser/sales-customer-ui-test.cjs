const { chromium } = require(process.argv[2]);
const assert = require("node:assert/strict");
const root = process.env.QLK_SALES_TEST_URL;
const demoSmoke = process.argv.includes("--verify-demo");
if (!root || (!demoSmoke && !/^QuanLyKho_Integration_SalesB_[A-Za-z0-9_]+$/.test(process.env.QLK_SALES_TEST_DATABASE || "")))
    throw new Error("Customer creation test requires isolated sales data.");

(async () => {
    const browser = await chromium.launch({
        executablePath: process.env.QLK_EDGE_PATH || "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
        headless: true
    });
    try {
        async function login(name) {
            const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
            page.setDefaultTimeout(10000);
            await page.goto(root + "/Account/Login");
            await page.getByLabel("Tên đăng nhập", { exact: true }).fill(name);
            await page.getByLabel("Mật khẩu", { exact: true }).fill(process.env.QLK_TEST_PASSWORD);
            await page.getByRole("button", { name: "Đăng nhập", exact: true }).click();
            await page.locator(".account-summary strong").getByText(name, { exact: true }).waitFor();
            return page;
        }

        const sales = await login("sales");
        assert.equal((await sales.goto(root + "/Sales/Create")).status(), 200);
        const warehouse = sales.getByLabel("Kho xuất", { exact: true });
        const assignedWarehouse = await warehouse.selectOption({ index: 1 });
        await sales.getByLabel("Sản phẩm dòng 1", { exact: true }).selectOption({ index: 1 });
        await sales.getByLabel("Số lượng dòng 1", { exact: true }).fill("2");
        await sales.getByLabel("Đơn giá dòng 1", { exact: true }).fill("25000");
        const launch = sales.getByRole("button", { name: "Thêm khách hàng", exact: true });
        await launch.click();
        const modal = sales.getByRole("dialog", { name: "Thêm khách hàng", exact: true });
        await modal.waitFor();
        await sales.waitForFunction(() => document.activeElement?.id === "new-customer-name");
        if (demoSmoke) {
            await modal.getByRole("button", { name: "Hủy", exact: true }).click();
            await modal.waitFor({ state: "hidden" });
            console.log("Live demo: sales can open and close the customer form.");
            return;
        }

        const token = await modal.locator('input[name="__RequestVerificationToken"]').inputValue();
        const endpoint = root + "/Sales/CreateCustomer";
        const invalid = await sales.request.post(endpoint, { form: {
            __RequestVerificationToken: token, WarehouseId: assignedWarehouse[0], Name: "   "
        } });
        assert.equal(invalid.status(), 400);
        const crossWarehouse = await sales.request.post(endpoint, { form: {
            __RequestVerificationToken: token, WarehouseId: 2147483647, Name: "Không được lưu"
        } });
        assert.equal(crossWarehouse.status(), 403);
        const noToken = await sales.request.post(endpoint, { form: {
            WarehouseId: assignedWarehouse[0], Name: "Không được lưu"
        } });
        assert.equal(noToken.status(), 400);

        const name = "Khách kiểm thử " + Date.now();
        await modal.getByLabel("Tên khách hàng", { exact: true }).fill(name);
        await modal.getByLabel(/^Điện thoại/).fill("0912345678");
        await modal.getByLabel(/^Email/).fill("khach@example.com");
        const response = sales.waitForResponse(res => res.url().endsWith("/Sales/CreateCustomer") && res.request().method() === "POST");
        await modal.getByRole("button", { name: "Lưu khách hàng", exact: true }).click();
        const result = await response;
        assert.equal(result.status(), 200);
        const customer = await result.json();
        assert.match(customer.code, /^KH-\d{6,}$/);
        await modal.waitFor({ state: "hidden" });
        assert.equal(await sales.getByLabel("Khách hàng", { exact: true }).inputValue(), String(customer.id));
        assert.equal(await sales.getByLabel("Số lượng dòng 1", { exact: true }).inputValue(), "2");
        assert.equal(await sales.getByLabel("Đơn giá dòng 1", { exact: true }).inputValue(), "25000");
        await sales.getByRole("button", { name: "Lưu đơn bán nháp", exact: true }).click();
        await sales.locator("main").getByText(name, { exact: false }).first().waitFor();
        assert.equal((await sales.goto(root + "/Partners/Edit?kind=customers&id=" + customer.id)).status(), 403);
        assert.equal((await sales.goto(root + "/Suppliers")).status(), 403);

        const operator = await login("operator");
        const operatorToken = await operator.locator('input[name="__RequestVerificationToken"]').first().inputValue();
        assert.equal((await operator.request.post(endpoint, { form: {
            __RequestVerificationToken: operatorToken, WarehouseId: assignedWarehouse[0], Name: "Không được lưu"
        } })).status(), 403);
        console.log("Sales customer flow passed: generated code, preserved draft, selected customer saved with order, validation and access rules.");
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });

