const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]));
const axePath=process.argv[3]&&path.resolve(process.argv[3]);
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:51966';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('output/upgrade-ui');fs.mkdirSync(out,{recursive:true});
const evidence={layouts:[],axe:[],pageErrors:[]};let browser;
async function login(name){
 const page=await browser.newPage({viewport:{width:375,height:900}});page.setDefaultTimeout(12000);
 page.on('pageerror',e=>evidence.pageErrors.push(e.message));
 await page.goto(base+'/Account/Login');
 const response=await page.request.get(base+'/DemoAccounts',{maxRedirects:0});
 assert.match(response.headers()['x-qlk-isolated-run']||'',/^[a-f0-9]{32}$/, 'Use a fresh preview from New-UpgradeQa.ps1');
 const directory=await response.json();const account=directory.find(a=>a.userName===name);
 assert.ok(account,'QA account '+name);await page.locator('[data-demo-open]').click();await page.locator('#demo-account-search').fill(name);
 await page.locator(`[data-demo-list] button[data-account-id="${account.id}"]`).click();
 await Promise.all([page.waitForURL(u=>!u.pathname.includes('/Account/Login')),page.locator('[data-demo-login]').click()]);
 return page;
}

async function scan(page,name){
 for (const width of [1440,375,320,768]){
  await page.setViewportSize({width,height:900});
  await page.evaluate(async()=>{scrollTo(0,0);await document.fonts.ready});
  const overflow=await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1);
  evidence.layouts.push({name,width,overflow});
  if(width!==375&&width!==1440)continue;
  if(!await page.evaluate(()=>!!window.axe))await page.addScriptTag({path:axePath});
  const violations=await page.evaluate(async()=>{const r=await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21a','wcag21aa','wcag22aa','best-practice']}});return r.violations.map(v=>({id:v.id,nodes:v.nodes.slice(0,3).map(n=>n.target)}));});
  evidence.axe.push({name,width,violations});
  await page.screenshot({path:path.join(out,name+'-'+width+'.png')});
 }
}
(async()=>{
 browser=await chromium.launch({channel:'msedge',headless:true});
 const admin=await login('admin'),worker=await login('operator');
 for(const [name,url] of Object.entries({home:'/',supply:'/Supply?warehouseId=1&status=LOW',balance:'/Inventory/Balance',work:'/DepartmentRequests?work=true',delivery:'/Exports/Details/1',transfer:'/Transfers'})){
  const response=await admin.goto(base+url);
  assert.equal(response.status(),200);
  if(name==='supply')await admin.locator('[data-supply="1-1"] summary').first().click();
  await scan(admin,name);
 }
 const route=process.env.QLK_SCAN_ROUTE||'/DepartmentRequests/Details/8';
 assert.match(route,/^\/DepartmentRequests\/Details\/\d+$/);
 await worker.goto(base+route);
 const product=worker.locator('[data-issue-product]').first();
 const codes=JSON.parse(await product.getAttribute('data-codes'));
 const bins=product.locator('[data-bin]'),first=bins.first();
 await first.locator('summary').click();
 await first.locator('[data-scan-product]').fill('WRONG');
 assert.match(await first.locator('[data-bin-error]').innerText(),/không khớp/);
 await first.locator('[data-scan-product]').fill(codes.at(-1));
 await first.locator('[data-scan-product]').press('Enter');
 await first.locator('[data-scan-bin]').fill('WRONG');
 assert.match(await first.locator('[data-bin-error]').innerText(),/không khớp/);
 await product.locator('[data-add-bin]').click();
 assert.equal(await bins.count(),2);
 for(let i=0;i<2;i++){
  const row=bins.nth(i);
  if(!await row.locator('details').evaluate(e=>e.open))await row.locator('summary').click();
  const option=row.locator('option[data-code]').nth(i);
  await row.locator('[data-scan-product]').fill(codes.at(-1));
  await row.locator('[data-scan-bin]').fill(await option.getAttribute('data-code'));
  await row.locator('[data-qty]').fill('1');
  assert.equal(await row.locator('[data-location]').inputValue(),await option.getAttribute('value'));
  assert.equal(await row.locator('[data-bin-error]').innerText(),'');
 }
 const indices=await product.locator('[name="lines.Index"]').evaluateAll(inputs=>inputs.map(i=>i.value));
 assert.equal(new Set(indices).size,2);
 await scan(worker,'scan');
 if(process.env.QLK_HANDOVER_RUN){
  const q=await worker.request.get(base+'/DemoAccounts');
  assert.equal(q.headers()['x-qlk-isolated-run'],process.env.QLK_HANDOVER_RUN);
  const before=await worker.locator('#main article').count();
  await Promise.all([worker.waitForResponse(r=>r.url().includes('/DepartmentRequests/Issue/')&&r.status()===302),
   worker.locator('[data-issue-lines] button[type=submit]').click()]);
  await worker.locator('#main article').nth(before).waitFor();
  assert.equal(await worker.locator('#main article').last().locator('li').count(),2);
  const receiver=await login('linh.ketoan');
  await receiver.goto(base+route);
  const receipt=receiver.locator('#main article').last();
  assert.equal(await receipt.locator('li').count(),1);
  assert.doesNotMatch(await receipt.innerText(),/VT-\d+/);
  receiver.once('dialog',async d=>d.accept());
  await Promise.all([receiver.waitForResponse(r=>r.url().includes('/DepartmentRequests/Receive/')&&r.status()===302),
   receipt.getByRole('button',{name:/Xác nhận đã nhận/}).click()]);
  await receipt.getByText(/Đã nhận · linh.ketoan/).waitFor();
  evidence.handover='PASS split posting through dynamic form, private receipt and confirmed handover';
  console.log(evidence.handover);
 }else{
  await bins.last().locator('[data-remove-bin]').click();assert.equal(await bins.count(),1);
 }
 const errors=[...evidence.layouts.filter(r=>r.overflow),...evidence.axe.filter(r=>r.violations.length),...evidence.pageErrors];
 console.log(JSON.stringify({layouts:evidence.layouts.length,axe:evidence.axe.length,errors}));
 assert.equal(errors.length,0);
})().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{
 fs.writeFileSync(path.join(out,'evidence.json'),JSON.stringify(evidence,null,2));
 await browser?.close();
});
