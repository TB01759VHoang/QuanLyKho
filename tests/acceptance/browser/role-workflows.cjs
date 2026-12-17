const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/roles-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
(async()=>{browser=await chromium.launch({channel:'msedge',headless:true});try{
const worker=await login('operator'),employee=await login('linh.ketoan'),head=await login('huyen.ketoan'),manager=await login('manager');
const audit=async (p,name)=>{
 const overflow=await p.evaluate(()=>document.documentElement.scrollWidth-innerWidth);
 evidence.layouts.push({name,overflow});assert.equal(overflow,0,name);
 if(fs.existsSync(axePath)){
  if(!await p.evaluate(()=>!!window.axe))await p.addScriptTag({path:axePath});
  const result=await p.evaluate(async()=>{const report=await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21aa']}});
   return report.violations.map(v=>({rule:v.id,impact:v.impact,nodes:v.nodes.map(n=>n.target)}))});
  evidence.axe.push({name,result});
  if(result.length)console.log(name,JSON.stringify(result).slice(0,500));
 }
 fs.writeFileSync(path.join(out,'browser.json'),JSON.stringify(evidence,null,2));
};
const go=async(p,url)=>{let res=await p.goto(base+url);assert.equal(res.status(),200,url);};
const click=async(p,selector)=>{const [response]=await Promise.all([p.waitForResponse(r=>r.request().method()==='POST'&&!r.url().includes('/CheckShortages')),p.locator(selector).click()]);let status=response.status();if(status!==302){console.log(status,(await p.locator('body').innerText()).slice(0,400));throw Error(selector)}await p.waitForLoadState('domcontentloaded')};
await go(worker,'/DepartmentRequests');
assert.equal(await worker.locator('main').getByRole('link',{name:'Soạn theo đợt',exact:true}).count(),1);
for(const p of [worker,manager]){
 await go(p,'/Imports');await go(p,'/Supply?warehouseId=1&search=SP-000006');
 assert.match(await p.locator('body').innerText(),/PN-20261118-000002/);
}
const create=async(q)=>{
 await go(employee,'/DepartmentRequests/Create');
 await employee.selectOption('#WarehouseId','1');await employee.fill('#Purpose','QA ca sáng '+Date.now());
 await employee.selectOption('#product-0','5');await employee.fill('#qty-0',String(q));
 await click(employee,'button[value=submit]');await employee.waitForURL(/Details\/\d+/);
 return new URL(employee.url()).pathname;
};
let path1=await create(30);
await go(head,path1);await head.locator('summary').filter({hasText:'Yêu cầu chỉnh sửa'}).first().click();
await head.fill('[name="review[0].Suggested"]','10');await head.fill('[name="review[0].Instruction"]','Đề nghị cấp 10');
await head.fill('#revision-note','Cần giảm số lượng');await click(head,'form:has(input[value=revision]) button[type=submit]');
await go(employee,path1);await employee.locator('a[href*="Requests/Edit"]').click();await employee.waitForURL(/Edit/);
await employee.setViewportSize({width:390,height:844});assert.match(await employee.locator('body').innerText(),/Đề nghị cấp 10/);
await audit(employee,'edit-390');await employee.screenshot({path:path.join(out,'edit-390.png'),fullPage:true});await employee.fill('#qty-0','10');
await click(employee,'button[value=submit]');await employee.waitForURL(/Details/);
for(const uri of [path1,await create(192)]){
 await go(head,uri);await click(head,'button[value=department]');await go(manager,uri);await click(manager,'button[value=warehouse]');
}
await go(worker,'/DepartmentBatches?warehouseId=1');await worker.waitForSelector('[name=digest]',{state:'attached'});
for(const w of [1366,390]){await worker.setViewportSize({width:w,height:900});await worker.screenshot({path:path.join(out,'batch-'+w+'.png'),fullPage:true});await audit(worker,'batch-'+w)}
await click(worker,'form[action*="/Pick"] button');
await worker.waitForSelector('input[name=counted]');await worker.check('input[name=counted]');await click(worker,'form:has(input[name=counted]) button');
await worker.getByText(/Đã ghi sổ .*phiếu/).first().waitFor();
await go(employee,path1);assert.equal(await employee.locator('[data-location]').count(),0);
await employee.locator('summary').filter({hasText:'Báo nhận thiếu'}).first().click();await employee.fill('[name=actual]','9');await employee.fill('[name=reason]','Thiếu một cuộn');
await click(employee,'button[value=report]');await employee.getByText('Chờ đối soát',{exact:true}).first().waitFor();
await go(employee,'/DepartmentRequests/Create');
await go(manager,'/Transfers/Create?fromWarehouseId=1&toWarehouseId=1');
await manager.selectOption('[name="Lines[0].StockId"]','8');await manager.selectOption('[name="Lines[0].ToLocationId"]','2');
await manager.fill('[name="Lines[0].Quantity"]','5');await click(manager,'form:has(#order-lines) button.btn-primary[type=submit]');
await manager.waitForURL(/Transfers\/Details/);await click(manager,'form[data-native-transfer-source] button');
await employee.selectOption('#WarehouseId','1');await employee.fill('#Purpose','QA quét hai mã');
for(let i=0;i<2;i++){
 if(!await employee.locator('#product-'+i).count())await employee.click('#add-request-line');
 await employee.selectOption('#product-'+i,String(8+i));await employee.fill('#qty-'+i,'8');
}
await click(employee,'button[value=submit]');await employee.waitForURL(/Details/);
const manual=new URL(employee.url()).pathname;
await go(head,manual);await click(head,'button[value=department]');await go(manager,manual);await click(manager,'button[value=warehouse]');
await go(worker,manual);
const rows=worker.locator('[data-issue-product]');assert.equal(await rows.count(),2);
const first=rows.first();
await first.locator('[data-qty]').fill('5');await first.locator('[data-add-bin]').click();
await first.locator('[data-qty]').last().fill('5');
assert.match(await first.locator('[data-issue-total]').innerText(),/10 \/ 8 · Dư 2/);
await first.locator('[data-qty]').last().fill('3');
assert.match(await first.locator('[data-issue-total]').innerText(),/8 \/ 8 · Còn 0/);
await first.locator('[data-remove-bin]').last().click();
assert.match(await first.locator('[data-issue-total]').innerText(),/5 \/ 8 · Còn 3/);
await audit(worker,'split-390');console.log('PASS XK03 live two-bin totals');
const enter=async i=>{
 const row=rows.nth(i),sku=JSON.parse(await row.getAttribute('data-codes'))[0];
 const bin=await row.locator('[data-location] option').nth(1).getAttribute('data-code');
 if(!await row.locator('details').evaluate(x=>x.open))await row.locator('summary').click();
 await row.locator('[data-scan-product]').fill(sku); return bin;
};
for(let i=0;i<2;i++){await rows.nth(i).locator('[data-location]').selectOption({index:1});await rows.nth(i).locator('[data-qty]').fill('3')}
await worker.selectOption('[data-scan-mode]','manual');
assert.equal(await first.locator('[data-scan-product]').isVisible(),false);
await worker.selectOption('[data-scan-mode]','scan');
assert.equal(await first.locator('[data-scan-product]').isVisible(),true);
const sku0=await enter(0);await rows.nth(0).locator('[data-scan-bin]').fill(sku0);
const confirm='form[data-issue-lines] button[type=submit]';
await worker.click(confirm);
assert.match(await rows.nth(1).locator('[data-bin-error]').innerText(),/mọi dòng/);
assert.equal(await worker.locator(confirm).getAttribute('aria-busy'),null);
assert.ok(await rows.nth(1).locator('[data-scan-product]').evaluate(x=>x===document.activeElement));
const bin1=await enter(1);await rows.nth(1).locator('[data-scan-bin]').fill('SAI');await worker.click(confirm);
assert.ok(await rows.nth(1).locator('[data-scan-bin]').evaluate(x=>x===document.activeElement));
assert.equal(await rows.nth(0).locator('[data-scan-bin]').inputValue(),sku0);
await rows.nth(1).locator('[data-scan-bin]').fill(bin1);await click(worker,confirm);
await go(employee,manual);await employee.getByText(/Đã cấp một phần/).first().waitFor();
console.log('PASS XK02 XK04 mixed scan, focus, rescan, partial posting');
await go(manager,'/DepartmentRequests/Performance?warehouseId=1');await manager.setViewportSize({width:390,height:844});await audit(manager,'report-390');
await go(worker,'/DepartmentRequests/Receipts');await audit(worker,'receipts-390');
await go(manager,'/Supply?warehouseId=1');await audit(manager,'supply-390');
assert.deepEqual(evidence.pageErrors,[]);
assert.equal(evidence.axe.length,evidence.layouts.length,'Thiếu kiểm tra axe');
assert.deepEqual(evidence.axe.flatMap(x=>x.result),[]);
fs.writeFileSync(path.join(out,'browser.json'),JSON.stringify({...evidence,completed:true},null,2));console.log('PASS 4 roles in browser, create x2, return, resubmit, approve twice, batch post, discrepancy',path1);
}finally{await browser.close()}})().catch(e=>{console.error(e);process.exitCode=1});
