const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require(process.env.QLK_PLAYWRIGHT_MODULE || 'playwright');

const base = process.env.QLK_COUNT_SHORTAGE_UI_URL || 'http://127.0.0.1:51867';
const url = new URL(base);
if (url.hostname !== '127.0.0.1' || url.port !== '51867' ||
    !/^QuanLyKho_Integration_CountShortage_[A-Za-z0-9_]+$/.test(process.env.QLK_COUNT_SHORTAGE_UI_QA || '')) {
    throw new Error('Use only the dedicated local CountShortage QA preview on port 51867.');
}
const out = path.resolve(process.env.QLK_COUNT_SHORTAGE_UI_OUT || 'tests/acceptance/out/count-shortage-ui');
fs.mkdirSync(out, { recursive: true });

(async () => {
    const browser = await chromium.launch({ channel: 'msedge', headless: true });
    const context = await browser.newContext({ viewport: { width: 1365, height: 900 } });
    const page = await context.newPage();
    page.setDefaultTimeout(15000);
    const errors = [];
    const checks = [];
    page.on('pageerror', error => errors.push(String(error)));
    const check = (ok, name) => {
        if (!ok) throw new Error(name);
        checks.push(name); process.stdout.write(`PASS UI ${name}\n`);
    };
    const click = async locator => Promise.all([page.waitForNavigation({ waitUntil: 'domcontentloaded' }), locator.click()]);
    const quick = async user => {
        await page.locator('[data-demo-open]').click();
        await page.locator('#demo-account-search').fill(user);
        const response = await page.request.get(base + '/DemoAccounts', {maxRedirects:0});
        if (response.headers()['x-qlk-count-target'] !== process.env.QLK_COUNT_SHORTAGE_UI_QA)
            throw new Error('Use the exact preview restored by Prepare-CountShortageQa.ps1.');
        const directory = await response.json();
        const account = directory.find(a => a.userName === user);
        if (!account) throw new Error('QA account not found');
        await page.locator(`[data-demo-list] button[data-account-id="${account.id}"]`).click();
        await click(page.locator('[data-demo-login]'));
    };
    const overflow = async name => check(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 2), name);
    try {
        await page.goto(base + '/Account/Login');
        await quick('operator');
        await page.goto(base + '/Counts/Create?warehouseId=1');
        const rows = page.locator('tbody tr');
        let chosen = -1, original;
        for (let i = 0; i < await rows.count(); i++) {
            const row = rows.nth(i);
            const value = Number((await row.locator('td').nth(2).innerText()).trim());
            if (!Number.isInteger(value)) throw new Error('Use whole-quantity QA fixtures.');
            await row.locator('input[name$=".ActualQuantity"]').fill(String(value));
            if (chosen < 0 && value >= 10) { chosen = i; original = value; }
        }
        if (chosen < 0) throw new Error('No suitable QA stock row.');
        await rows.nth(chosen).locator('input[name$=".ActualQuantity"]').fill(String(original - 2));
        await click(page.getByRole('button', { name: 'Lưu phiên kiểm kê', exact: true }));
        const countPath = new URL(page.url()).pathname;
        await click(page.getByRole('link', { name: 'Mở hồ sơ xử lý thiếu', exact: true }));
        const casePath = new URL(page.url()).pathname;
        check(await page.locator('[data-shortage-status]').getAttribute('data-shortage-status') === 'OPEN', 'automatic-case-link');
        await click(page.getByRole('button', { name: 'Nhận xác minh', exact: true }));
        await click(page.getByRole('button', { name: 'Gửi phương án cho quản lý', exact: true }));
        check(await page.locator('[role="alert"]').filter({ hasText: 'Nhập nguyên nhân' }).count() > 0, 'missing-evidence-has-recovery-message');
        await page.getByLabel('Nguyên nhân', { exact: true }).selectOption('LOSS');
        await page.getByLabel('Phương án đề xuất', { exact: true }).selectOption('ADJUST_STOCK');
        await page.getByLabel('Kết quả xác minh', { exact: true }).fill('Đã kiểm tra lại ô chứa và chứng từ; xác nhận thiếu 2 đơn vị.');
        await page.getByLabel('Biên bản và chứng từ đối chiếu', { exact: true }).fill('BB-KK-UI-20261209');
        await click(page.getByRole('button', { name: 'Lưu xác minh', exact: true }));
        await page.setViewportSize({ width: 375, height: 812 });
        check(await page.locator('[data-shortage-primary] tbody tr').count() === 1, 'mobile-prioritizes-affected-line');
        await overflow('mobile-investigation-no-horizontal-overflow');
        await page.screenshot({ path: path.join(out, 'investigation-mobile.png'), fullPage: true });
        await page.setViewportSize({ width: 1365, height: 900 });
        await quick('admin');
        await page.goto(base + countPath);
        await page.locator('input[name="quantity"]').fill(String(original - 2));
        await click(page.getByRole('button', { name: 'Lưu số đếm lần 2', exact: true }));
        await quick('operator');
        await page.goto(base + casePath);
        await click(page.getByRole('button', { name: 'Gửi phương án cho quản lý', exact: true }));
        check(await page.locator('[data-shortage-status]').getAttribute('data-shortage-status') === 'SUBMITTED', 'real-ui-submits-proposal');
        await quick('manager');
        await page.goto(base + casePath);
        await page.getByLabel('Căn cứ duyệt hoặc yêu cầu xử lý tiếp', { exact: true }).fill('Đã đối chiếu biên bản; đồng ý điều chỉnh giảm đúng 2.');
        await click(page.getByRole('button', { name: 'Duyệt phương án xử lý', exact: true }));
        check(await page.locator('[data-shortage-status]').getAttribute('data-shortage-status') === 'APPROVED', 'real-ui-approves-independent-proposal');
        await click(page.getByRole('link', { name: 'Mở phiên kiểm kê', exact: true }));
        await page.getByLabel('Lý do duyệt', { exact: true }).fill('Chốt theo hồ sơ thiếu kiểm kê đã được duyệt.');
        await click(page.getByRole('button', { name: 'Duyệt kiểm kê', exact: true }));
        await click(page.getByRole('button', { name: 'Xác nhận chốt kiểm kê', exact: true }));
        await page.goto(base + casePath);
        check(await page.locator('[data-shortage-status]').getAttribute('data-shortage-status') === 'CLOSED', 'real-ui-posting-completes-case');
        await overflow('desktop-completed-no-horizontal-overflow');
        await page.screenshot({ path: path.join(out, 'completed-desktop.png'), fullPage: true });
        await page.setViewportSize({ width: 375, height: 812 });
        await overflow('mobile-completed-no-horizontal-overflow');
        await page.screenshot({ path: path.join(out, 'completed-mobile.png'), fullPage: true });
        await page.goto(base + '/CountShortages');
        await overflow('mobile-list-no-horizontal-overflow');
        await page.screenshot({ path: path.join(out, 'list-mobile.png'), fullPage: true });
        check(errors.length === 0, 'no-browser-script-errors');
        fs.writeFileSync(path.join(out, 'result.json'), JSON.stringify({ base, countPath, casePath, checks, errors }, null, 2));
    } catch (error) {
        await page.screenshot({ path: path.join(out, 'failure.png'), fullPage: true }).catch(() => {});
        fs.writeFileSync(path.join(out, 'failure.txt'), String(error.stack || error));
        throw error;
    } finally {
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
