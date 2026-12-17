const assert = require('node:assert/strict');
const path = require('node:path');
const { chromium } = require(path.resolve(process.argv[3] || 'output/impeccable-ui-tools/node_modules/playwright'));

const base = process.env.QLK_DEPARTMENT_TEST_URL;
const runId = process.env.QLK_ROLE_QA_ID;
assert.match(base || '', /^http:\/\/127\.0\.0\.1:\d+$/);
assert.match(runId || '', /^[a-f0-9]{32}$/);

async function open(page, route) {
    const response = await page.goto(new URL(route, base).href);
    assert.equal(response.status(), 200, route);
}

async function signIn(browser, name) {
    const page = await browser.newPage();
    page.setDefaultTimeout(12000);
    await open(page, '/Account/Login');
    const directory = await page.request.get(base + '/DemoAccounts');
    assert.equal(directory.headers()['x-qlk-isolated-run'], runId, 'Use an isolated upgrade QA database.');
    const user = (await directory.json()).find(item => item.userName === name);
    assert.equal(user?.canLogin, true, name);
    await page.locator('[data-demo-open]').click();
    await page.locator('#demo-account-search').fill(name);
    await page.locator(`[data-demo-list] button[data-account-id="${user.id}"]`).click();
    await Promise.all([page.waitForURL(url => url.pathname !== '/Account/Login'), page.locator('[data-demo-login]').click()]);
    return page;
}

async function yc01(browser) {
    const employee = await signIn(browser, 'linh.ketoan');
    const head = await signIn(browser, 'huyen.ketoan');
    const manager = await signIn(browser, 'manager');
    await open(employee, '/DepartmentRequests/Create');
    await employee.locator('[name="WarehouseId"]').selectOption('1');
    await employee.locator('[name="Purpose"]').fill('QA kiểm tra trưởng phòng trả sửa hai dòng');
    await employee.locator('#product-0').selectOption('3');
    await employee.locator('#qty-0').fill('6');
    if (!await employee.locator('#product-1').count()) await employee.locator('#add-request-line').click();
    await employee.locator('#product-1').selectOption('5');
    await employee.locator('#qty-1').fill('8');
    await Promise.all([
        employee.waitForURL(/DepartmentRequests\/Details\/\d+$/),
        employee.getByRole('button', { name: 'Gửi trưởng phòng duyệt', exact: true }).click()
    ]);
    const details = employee.url();
    await open(head, details);
    await head.getByText('Yêu cầu chỉnh sửa', { exact: true }).first().click();
    const review = head.locator('form:has(input[value="revision"])');
    await review.locator('[name="review[0].Suggested"]').fill('4');
    await review.locator('[name="review[1].Suggested"]').fill('5');
    await review.locator('#revision-note').fill('Giảm cả hai dòng theo nhu cầu thực tế.');
    const [returned] = await Promise.all([
        head.waitForNavigation(),
        review.getByRole('button', { name: 'Yêu cầu chỉnh sửa', exact: true }).click()
    ]);
    assert.equal(returned.status(), 200, 'Trưởng phòng mở được chi tiết sau khi trả sửa hai dòng.');
    await open(employee, details);
    assert.equal(await employee.locator('[data-request-status]').getAttribute('data-request-status'), 'DRAFT');
    assert.equal(await employee.getByText('Trưởng phòng yêu cầu điều chỉnh', { exact: true }).count(), 2);
    await employee.getByRole('link', { name: 'Chỉnh sửa yêu cầu', exact: true }).click();
    const products = await employee.locator('#request-lines select').evaluateAll(inputs => inputs.map(input => input.value));
    await employee.locator(`#qty-${products.indexOf('3')}`).fill('4');
    await employee.locator(`#qty-${products.indexOf('5')}`).fill('5');
    await Promise.all([
        employee.waitForURL(details),
        employee.getByRole('button', { name: 'Gửi trưởng phòng duyệt', exact: true }).click()
    ]);
    assert.equal(await employee.locator('[data-request-status]').getAttribute('data-request-status'), 'SUBMITTED');
    for (const [page, step, status] of [[head, 'department', 'DEPARTMENT_APPROVED'], [manager, 'warehouse', 'APPROVED']]) {
        await open(page, details);
        await Promise.all([page.waitForNavigation(), page.locator(`button[name="step"][value="${step}"]`).click()]);
        assert.equal(await page.locator('[data-request-status]').getAttribute('data-request-status'), status);
    }
    console.log('PASS YC-01: trả sửa hai dòng, giữ mã phiếu, gửi và duyệt lại đủ hai cấp.');
}

async function xk01(browser) {
    const manager = await signIn(browser, 'manager');
    const worker = await signIn(browser, 'operator');
    const details = '/Exports/Details/2';
    await open(manager, details);
    const postButton = manager.getByRole('button', { name: 'Xác nhận chốt xuất', exact: true });
    await postButton.waitFor();
    await open(worker, '/Exports/Edit/2');
    await worker.getByRole('spinbutton', { name: 'Số xuất dòng 1' }).fill('12');
    await Promise.all([
        worker.waitForURL(new URL(details, base).href),
        worker.getByRole('button', { name: 'Lưu phiếu chờ chốt', exact: true }).click()
    ]);
    await Promise.all([manager.waitForNavigation(), postButton.click()]);
    assert.match(await manager.locator('main').innerText(), /Phiếu xuất đã thay đổi/);
    await postButton.waitFor();
    assert.equal(await manager.getByText('Mã ghi sổ', { exact: false }).count(), 0);
    await Promise.all([manager.waitForNavigation(), postButton.click()]);
    assert.equal(await postButton.count(), 0);
    assert.match(await manager.locator('main').innerText(), /Mã ghi sổ/);
    console.log('PASS XK-01: màn cũ bị từ chối, tải lại rồi mới chốt được phiếu đã sửa.');
}

async function kk01(browser) {
    const counter = await signIn(browser, 'operator-b');
    const manager = await signIn(browser, 'manager');
    await open(counter, '/Counts/Create?warehouseId=2');
    const rows = counter.locator('form[method="post"] tbody tr');
    assert.ok(await rows.count() > 0);
    let firstSystemQuantity;
    for (const [index, row] of (await rows.all()).entries()) {
        const quantity = Number((await row.locator('td').nth(2).textContent()).trim().replace(',', '.'));
        assert.ok(Number.isFinite(quantity));
        if (index === 0) firstSystemQuantity = quantity;
        await row.getByRole('spinbutton').fill(String(quantity + (index === 0 ? 1 : 0)));
    }
    await Promise.all([
        counter.waitForURL(/Counts\/Details\/\d+$/),
        counter.getByRole('button', { name: 'Lưu phiên kiểm kê', exact: true }).click()
    ]);
    const details = counter.url();
    await open(manager, details);
    const approve = manager.getByRole('button', { name: 'Duyệt kiểm kê', exact: true });
    await manager.locator('#reason').fill('Rà soát kết quả đã xem.');
    await counter.getByRole('spinbutton', { name: 'Đếm thực tế dòng 1', exact: true }).fill(String(firstSystemQuantity));
    await Promise.all([counter.waitForNavigation(), counter.getByRole('button', { name: 'Lưu số đếm', exact: true }).click()]);
    await Promise.all([manager.waitForNavigation(), approve.click()]);
    assert.match(await manager.locator('main').innerText(), /Số đếm đã thay đổi/);
    await approve.waitFor();
    assert.equal(await manager.getByRole('heading', { name: /^Điều chỉnh / }).count(), 0);
    await manager.locator('#reason').fill('Đã xem lại và xác nhận đủ số.');
    await Promise.all([manager.waitForNavigation(), approve.click()]);
    assert.equal(await approve.count(), 0);
    assert.equal(await manager.getByRole('heading', { name: /^Điều chỉnh / }).count(), 0);
    console.log('PASS KK-01: duyệt từ màn cũ bị chặn, xem lại mới đóng kiểm kê đủ số.');
}

(async () => {
    const browser = await chromium.launch({ channel: 'msedge', headless: true });
    try {
        const selected = process.argv[2];
        if (!selected || selected === 'yc01') await yc01(browser);
        if (!selected || selected === 'xk01') await xk01(browser);
        if (!selected || selected === 'kk01') await kk01(browser);
    } finally {
        await browser.close();
    }
})().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
