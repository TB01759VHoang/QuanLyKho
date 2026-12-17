const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/dashboards-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
 const [loginResponse]=await Promise.all([
   page.waitForResponse(r=>r.request().method()==='POST' && new URL(r.url()).pathname==='/DemoAccounts/Login'),
   page.locator('[data-demo-login]').click()
 ]);
 assert.equal(loginResponse.status(),302,name+' demo login failed; use a fresh preview for this suite');
 await page.waitForURL(url=>url.pathname==='/' || url.pathname==='/Drivers');
 return page;
}
(async()=>{browser=await chromium.launch({channel:'msedge',headless:true});try{
const cases=[
 ['admin',['accounts','warehouse-work'],['my-orders','driver-trips','review-age']],
 ['manager',['warehouse-work','request-tasks'],['accounts','my-orders']],
 ['operator',['warehouse-work','request-tasks'],['accounts','review-age','purchases']],
 ['sales',['my-orders','my-followup'],['accounts','warehouse-work']],
 ['demo.mua',['purchases','sourcing'],['warehouse-work','my-orders']],
 ['demo.doisoat',['book-volume','corrections'],['my-orders','warehouse-work']],
 ['demo.taixe',['driver-trips'],['book-volume','warehouse-work']],
 ['linh.ketoan',['request-tasks'],['accounts','review-age']],
 ['huyen.ketoan',['review-age','request-tasks'],['accounts','warehouse-work']],
 ['tuan.sanxuat',['review-age','request-tasks'],['warehouse-work','book-volume']]
];
const failures=[];
for(const [name,include,exclude] of cases){
 try{
 const p=await login(name);
 await p.waitForLoadState('domcontentloaded');
 const main=p.locator('main');
 const panels=await main.locator('[data-chart]').evaluateAll(items=>items.map(x=>x.dataset.chart));
 console.log(name,panels.join(','),p.url());
 for(const id of include)assert.ok(panels.includes(id),name+' missing '+id);
 for(const id of exclude)assert.ok(!panels.includes(id),name+' leaked '+id);
 const hasWarehouse=['admin','operator','manager'].includes(name);
 assert.equal(await main.locator('.movement').count(),Number(hasWarehouse));
 assert.equal(await main.locator('.stock-overview').count(),Number(hasWarehouse||name==='demo.mua'));
 if(name==='demo.doisoat')assert.equal(await main.locator('[data-band],[data-series]').count(),0);
 else if(!hasWarehouse&&name!=='demo.mua')assert.equal(await main.locator('[data-band],[data-series],a[href*="/Inventory"]').count(),0);
 for(const width of [1366,390]){
  await p.setViewportSize({width,height:860});
  const key=name+'-'+width;
  await p.screenshot({path:path.join(out,key+'.png'),fullPage:true});
  const overflow=await p.evaluate(()=>document.documentElement.scrollWidth-innerWidth);
  evidence.layouts.push({key,overflow});
  if(!await p.evaluate(()=>!!window.axe))await p.addScriptTag({path:axePath});
  const problems=await p.evaluate(async()=> (await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21aa']}})).violations.map(v=>[v.id,v.nodes.map(n=>n.target)]));
  if(problems.length)evidence.axe.push({key,problems});
 }
 const links=await main.locator('.job-chart a[href^="/"]').evaluateAll(as=>[...new Set(as.map(a=>a.href))]);
 for(const href of links){
   const r=await p.request.get(href,{maxRedirects:0});
   assert.equal(r.status(),200,name+' link '+href);
 }
 if(['demo.mua','operator','sales','demo.doisoat'].includes(name)){
  const denied=await p.request.get(base+'/?warehouseId=2',{maxRedirects:0});
  assert.ok([302,403].includes(denied.status()),name+' cross warehouse');
 }
 if(name==='sales'){
   await main.locator('[data-chart="my-orders"] .job-key').first().click();
   await p.waitForURL(u=>u.searchParams.get('mine')==='True'||u.searchParams.get('mine')==='true');
   assert.equal(await p.locator('input[name="mine"]').count(),1);
 }
 if(name==='linh.ketoan'){
  await p.goto(base+'/DepartmentRequests/Create');
  await p.selectOption('#WarehouseId','1');await p.fill('#Purpose','Kiểm tra bảng tổng quan theo vai trò');
  await p.selectOption('#product-0','5');await p.fill('#qty-0','2');
  await p.click('button[value=submit]');await p.waitForURL(/Details\/\d+/);
 }
 if(name==='huyen.ketoan'){
  assert.ok(Number(await main.locator('[data-chart="review-age"] b').innerText())>0);
  await main.locator('[data-chart="review-age"] header a').click();
  await p.getByText('Kiểm tra bảng tổng quan theo vai trò').first().waitFor();
 }
 await p.close();
 }catch(e){failures.push([name,e.message.slice(0,320)]);console.log('FAIL',name,e.message.slice(0,300));}
}
fs.writeFileSync(path.join(out,'roles.json'),JSON.stringify({...evidence,failures},null,2));
assert.deepEqual(failures,[]);assert.deepEqual(evidence.pageErrors,[]);assert.deepEqual(evidence.axe,[]);
assert.ok(evidence.layouts.every(l=>l.overflow===0));
console.log('PASS dashboards, role scopes and links, 10 accounts, 20 layouts');
}finally{await browser.close()}})().catch(e=>{console.error(e);process.exitCode=1});
