const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/bands-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
const p=await login('admin');
const go=async url=>{const r=await p.goto(base+url);assert.equal(r.status(),200,url)};
const inspect=async name=>{
 for(const width of [1366,390]){
  await p.setViewportSize({width,height:850});
  const key=name+'-'+width;
  const overflow=await p.evaluate(()=>document.documentElement.scrollWidth-innerWidth);
  await p.screenshot({path:path.join(out,key+'.png')});
  if(!await p.evaluate(()=>!!window.axe))await p.addScriptTag({path:axePath});
  const errors=await p.evaluate(async()=> (await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21aa']}})).violations.map(v=>[v.id,v.nodes.map(n=>n.target)]));
  evidence.layouts.push({key,overflow}); evidence.axe.push(...errors);
  console.log(key,overflow,JSON.stringify(errors).slice(0,240));
 }
};
const rule=async (sku,numbers)=>{
 await go('/Supply?warehouseId=1&search=SP-'+String(sku).padStart(6,'0'));
 const section=p.locator('[data-supply="1-'+sku+'"]');
 await section.locator('summary').filter({hasText:'Chỉnh ngưỡng'}).click();
 const form=section.locator('form[action*="/Supply/Rule"]');
 for(const [i,n] of ['safety','minimum','target','maximum'].entries())await form.locator('[name="'+n+'"]').fill(String(numbers[i]));
 await Promise.all([p.waitForResponse(r=>r.request().method()==='POST'&&r.url().includes('/Supply/Rule')&&r.status()===302),form.locator('button').click()]);
 await p.waitForLoadState('domcontentloaded');
};
await rule(3,[1,10,30,100]);
await rule(1,[5,15,20,40]);
await rule(5,[100,200,200,200]);
await rule(3,[11,10,20,100]); // greater than minimum
await rule(3,[1,5,101,100]); // target above maximum
await go('/?warehouseId=1');
await inspect('dashboard');
assert.equal(await p.locator('.dash-chart').count(),6);
assert.equal(await p.locator('[data-chart="accounts"]').count(),1);
assert.equal(await p.locator('[data-chart="warehouse-work"]').count(),1);
assert.equal(await p.locator('.dash-details').getAttribute('open'),null);
const activity=async kind=>Number(await p.locator('[data-move="'+kind+'"] strong').textContent({timeout:1200}).catch(()=>0));
const inbound=await activity('IMPORT'),outbound=(await activity('EXPORT'))+(await activity('DEPARTMENT_ISSUE'));
console.log('Warehouse 1 / 30 days',inbound,outbound);
if(inbound+outbound>0){
 const range=p.locator('[data-flow] input');
 const points=JSON.parse(await range.getAttribute('data-series'));
 assert.equal(points.length,30);
 assert.deepEqual(points[29].slice(1),[String(inbound),String(outbound)]);
 await range.press('Home');
 assert.ok((await p.locator('.flow-readout').innerText()).includes(points[0][0]));
 await range.press('End');
 assert.ok((await p.locator('.flow-readout').innerText()).includes(points[29][0]));
}
for(const days of [7,90]){
 await p.locator('.date-range a').filter({hasText:days+' ngày'}).click();
 await p.waitForURL(u=>u.searchParams.get('days')===String(days)&&u.searchParams.get('warehouseId')==='1');
 assert.equal(await p.locator('.date-range [aria-current]').innerText(),days+' ngày');
}
await p.locator('.home-filter select').selectOption('2');
await p.locator('.home-filter button').click();
await p.waitForURL(u=>u.searchParams.get('days')==='90'&&u.searchParams.get('warehouseId')==='2');
assert.equal(await activity('DEPARTMENT_ISSUE'),0);
assert.equal(await p.locator('[aria-labelledby="request-title"] .state-bar').count(),0);
await go('/?warehouseId=1&days=90');
if(await activity('IMPORT')>0){
 await p.locator('[data-move="IMPORT"]').click();
 await p.waitForURL(u=>u.pathname.includes('/Inventory/History')&&u.searchParams.get('movement')==='IMPORT'&&u.searchParams.get('warehouseId')==='1');
 const labels=await p.locator('tbody td:nth-child(2)').allTextContents();
 assert.ok(labels.length>0&&labels.every(t=>['Nhập mua','Nhập cách ly'].includes(t)));
 await go('/?warehouseId=1&days=90');
}
await p.locator('[aria-labelledby="request-title"] .state-bar').first().click();
await p.waitForURL(u=>u.pathname.includes('DepartmentRequests')&&u.searchParams.has('status')&&u.searchParams.get('warehouseId')==='1');
for(const [band,id] of [['SAFETY',1],['MAX',3],['OK',5],['MIN',6]]){
 await go('/?warehouseId=1');
 const link=p.locator('[data-band="'+band+'"]');
 assert.ok(Number(await link.locator('strong').innerText())>0);
 await link.click();
 await p.locator('[data-supply="1-'+id+'"]').waitFor();
 assert.equal(await p.locator('[data-supply^="2-"]').count(),0);
 if(id===3){
  const row=p.locator('[data-supply="1-3"]');
  await row.locator('summary').filter({hasText:'Chỉnh ngưỡng'}).click();
  assert.equal(await row.locator('#safe-1-3').inputValue(),'1');
  assert.equal(await row.locator('#target-1-3').inputValue(),'30');
  await inspect('overstock');
  await row.locator('h2 a').click();
  assert.match(await p.locator('main').innerText(),/Tối đa 100/);
 }
}
await go('/Products?search=SP-000003');
await p.getByRole('link',{name:'Xem chi tiết SP-000003'}).click();
await p.getByRole('heading',{name:/Ngưỡng tồn theo kho/}).waitFor();
assert.match(await p.locator('main').innerText(),/100/);
await inspect('product');
await go('/Products/Edit');
const units=(await p.locator('#UnitId option').allTextContents()).map(x=>x.toLowerCase());
for(const u of ['ram','g','kg','chai','cuộn','cái','lốc','vỉ','thùng'])assert.equal(units.filter(x=>x===u).length,1,u);
await go('/Lookups?kind=units&search=Ram');
await inspect('units');
await p.locator('input[id^=lookup-]').first().fill('g');
await p.locator('button.compact-action.save').first().click();
await go('/Lookups?kind=units&search=Ram');
assert.equal(await p.locator('input[id^=lookup-]').first().inputValue(),'Ram');
await go('/Warehouses');
await inspect('warehouse');
await p.locator('a.detail-link.eye').first().click();
await p.getByRole('link',{name:'Sửa kho'}).waitFor();
await go('/Returns?kind=supplier');
await inspect('returns');
const employee=await login('linh.ketoan');await employee.goto(base+'/');
assert.equal(await employee.locator('[data-band]').count(),0);
assert.equal(await employee.locator('.stock-overview,.movement,[data-move]').count(),0);
assert.equal(await employee.locator('#request-title').count(),1);
fs.writeFileSync(path.join(out,'report.json'),JSON.stringify(evidence,null,2));
assert.deepEqual(evidence.pageErrors,[]);assert.deepEqual(evidence.axe,[]);
assert.ok(evidence.layouts.every(l=>l.overflow===0));
console.log('PASS inventory limits, filtered dashboard, units, mobile actions, permissions');
}finally{await browser.close()}})().catch(e=>{console.error(e);process.exitCode=1});
