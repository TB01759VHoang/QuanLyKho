const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/role-demo-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
const evidence={layouts:[],axe:[],pageErrors:[]};let browser;
async function login(name){
 const page=await browser.newPage({viewport:{width:1366,height:850}});page.setDefaultTimeout(12000);
 page.on('pageerror',e=>evidence.pageErrors.push(e.message));
 await page.goto(base+'/Account/Login');
 const response=await page.request.get(base+'/DemoAccounts',{maxRedirects:0});
 assert.match(response.headers()['x-qlk-isolated-run']||'',/^[a-f0-9]{32}$/, 'Use a fresh preview from New-UpgradeQa.ps1');
 assert.equal(response.headers()['x-qlk-isolated-run'],process.env.QLK_ROLE_QA_ID);
 const directory=await response.json();const account=directory.find(a=>a.userName===name);
 assert.ok(account,'QA account '+name);await page.locator('[data-demo-open]').click();await page.locator('#demo-account-search').fill(name);
 await page.locator(`[data-demo-list] button[data-account-id="${account.id}"]`).click();
 await Promise.all([page.waitForURL(u=>!u.pathname.includes('/Account/Login')),page.locator('[data-demo-login]').click()]);
 return page;
}
// Add example tasks once on a fresh local upgrade preview with demo roles.
(async()=>{
 browser=await chromium.launch({channel:'msedge',headless:true});
 try{
 const p=await login('linh.ketoan');
 for(const [product,qty,purpose] of [[5,2,'Đóng thùng hồ sơ kế toán tháng 12'],[7,1,'Chuẩn bị dụng cụ cho bàn tiếp nhận chứng từ'],[6,2,'In chứng từ đối soát cuối tháng']]){
    await p.goto(base+'/DepartmentRequests/Create');
    await p.selectOption('#WarehouseId','1');await p.fill('#Purpose',purpose);
    await p.selectOption('#product-0',String(product));await p.fill('#qty-0',String(qty));
    await p.click('button[value=submit]');await p.waitForURL(/Details\/\d+/);
    assert.equal(await p.locator('[data-request-status]').getAttribute('data-request-status'),'SUBMITTED');
    console.log('Request',p.url());
 }
 const reviewer=await login('trang.ketoan');
 await reviewer.goto(base+'/Work/Review');
 assert.equal(await reviewer.locator('input[name=selected]').count(),2);
 assert.match(await reviewer.innerText('main'),/1 phiếu cần xem riêng/);
 const op=await login('operator');
 await op.goto(base+'/Work/New?kind=SUPPLY&warehouseId=1&productId=6');
 await op.fill('input[name=quantity]','4');
 await op.fill('textarea[name=reason]','Dự phòng mực máy in cho kỳ đối soát cuối tháng. Vui lòng kiểm tra nguồn hàng.');
 await op.click('main form button');await op.waitForURL(base+'/Work');
 const buyer=await login('demo.mua');await buyer.goto(base+'/Work');
 assert.match(await buyer.innerText('main'),/Dự phòng mực máy in/);
 const accounting=await login('demo.doisoat');await accounting.goto(base+'/Work/Finance');
 assert.equal(await accounting.locator('.work-row').count(),2);
 console.log('PASS ready for manual review, two eligible, one shortage, buyer proposal and two refunds');
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
