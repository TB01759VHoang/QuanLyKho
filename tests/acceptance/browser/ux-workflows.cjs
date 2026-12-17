const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/ux-final-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
const failures=[];
async function layout(p,screen){
 for(const width of [1366,390]){
  const key=screen+'-'+width;
  await p.setViewportSize({width,height:844});
  const overflow=await p.evaluate(()=>document.documentElement.scrollWidth-innerWidth);
  evidence.layouts.push({key,overflow});
  if(overflow>1)failures.push([key,'overflow',overflow]);
  await p.screenshot({path:path.join(out,key+'.png')});
  if(!await p.evaluate(()=>!!window.axe))await p.addScriptTag({path:axePath});
  const problems=await p.evaluate(async()=> (await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21aa']}})).violations.map(v=>[v.id,v.nodes.map(n=>n.target)]));
  if(problems.length)evidence.axe.push({key,problems});
 }
}
(async()=>{browser=await chromium.launch({channel:'msedge',headless:true});
try{
for(const name of ['demo.mua','sales','linh.ketoan','huyen.ketoan','demo.doisoat','operator','manager','demo.taixe','admin']){
 let p;
 try{
  p=await login(name);
  await p.waitForLoadState('domcontentloaded');
  const nav=p.locator('.app-sidebar .nav-main');
  const labels=await nav.evaluateAll(nodes=>nodes.map(node=>(node.querySelector(':scope > summary')??node).innerText.trim()));
  console.log(name,labels);
  if(name==='demo.taixe')assert.deepEqual(labels,['Chuyến của tôi']);
  else{
   assert.deepEqual(labels.slice(0,2),['Tổng quan','Công việc của tôi']);
   assert.ok(await p.locator('main .today-actions > a').count()<=2,name+' has competing dashboard actions');
  }
  if(['operator','manager','admin'].includes(name)){
   for(const label of ['Tồn kho','Nhập kho','Xuất kho','Kiểm kê kho'])
    assert.ok(labels.includes(label),name+' missing '+label);
  }
  const more=p.locator('.app-sidebar .nav-more');
  if(await more.count()){
   assert.equal(await more.getAttribute('open'),null);
   assert.equal(labels.at(-1),'Chức năng khác');
   if(name==='admin'){
    await more.locator('summary').click();
    assert.ok(await more.getByRole('link',{name:'Cài đặt vận hành'}).isVisible());
    await more.locator('summary').click();
   }
  }
  const links=await p.locator('.app-sidebar a.nav-link,.today-panel a').evaluateAll(as=>[...new Set(as.map(a=>a.href))]);
  for(const link of links){
   assert.ok(link.startsWith(base+'/'));
   const r=await p.request.get(link);
   if(!r.ok()||r.url().includes('/Account/'))failures.push([name,link,r.status(),r.url()]);
  }
  await p.goto(base+'/Help');
  for(const link of await p.locator('main a[href^="/"]').evaluateAll(as=>[...new Set(as.map(a=>a.href))])){
   const r=await p.request.get(link);
   if(!r.ok()||r.url().includes('/Account/'))failures.push([name,link,r.status(),r.url()]);
  }
  if(name==='demo.mua'){
   await p.goto(base+'/');
   const received=p.locator('[data-chart="purchases"] .job-key').filter({hasText:'Đã nhận đủ'});
   assert.equal(await received.locator('strong').innerText(),'6');
   await received.click();
   assert.match(p.url(),/status=COMPLETED/i);
   const rows=p.locator('main tbody tr:has(.detail-link)');
   assert.equal(await rows.count(),6);
   const detail=await rows.first().locator('.detail-link').getAttribute('href');
   await p.goto(base+detail);
   assert.match(await p.innerText('main'),/Đã nhận đủ/);
   await p.goto(base+'/Supply');await layout(p,'supply');
   assert.ok(await p.locator('.supply-brief').count());
   if(process.env.QLK_DEMO_RETURNS==='1'){
    const waiting=p.locator('.supply-brief').filter({hasText:/Kiểm 80/}).first();
    assert.match(await waiting.innerText(),/dự kiến mua thêm 0/);
    await p.goto(base+'/Returns/Details/3?kind=customer');
    assert.match(await p.innerText('main'),/Đã nhập hàng trả/);
    assert.equal(await p.locator('main a[href*="/Exports/"]').count(),0);
    assert.match(await p.innerText('.return-state'),/Chờ chi/);
    assert.match(await p.innerText('.return-state'),/Còn chờ liên kết/);
   }
  }
  if(name==='sales'){
   await p.goto(base+'/');
   assert.equal(await p.locator('.today-actions a[href*="/Sales/Edit/"]').count(),1);
   await p.goto(base+'/Sales');await layout(p,'sales');
   assert.equal(await p.locator('.scope-switch a[aria-current]').innerText(),'Đơn của tôi');
   await p.locator('.scope-switch a[href*="mine=false"]').click();
   assert.match(await p.locator('.scope-switch a[aria-current]').innerText(),/Tất cả/);
  }
  if(name==='linh.ketoan'){
   await p.goto(base+'/');
   await p.locator('.today-actions a[href*="Create"]').click();
   await layout(p,'request');
   assert.equal(await p.locator('#request-lines tr').count(),1);
   const box=await p.locator('#product-0').boundingBox();
   assert.ok(box.y+box.height<844,'Choose item above fold');
   await p.fill('#find-item','xyz012noitem');
   assert.match(await p.innerText('#find-result'),/Không tìm/);
   await p.fill('#find-item','');
   await p.selectOption('#WarehouseId','1');
   await p.selectOption('#product-0','6');
   const result=p.waitForResponse(r=>r.request().method()==='POST'&&r.url().toLowerCase().includes('shortage'));
   await p.fill('#qty-0','2');
   assert.deepEqual(Object.keys(await (await result).json()),['shortageProductIds']);
   await p.getByText('Kho chưa đủ hàng',{exact:false}).first().waitFor();
   await p.click('#add-request-line');assert.equal(await p.locator('#request-lines tr').count(),2);
   await p.goto(base+'/DepartmentRequests/Details/5');
   assert.match(await p.innerText('main'),/biên bản cũ|đã đối chiếu/i);
   assert.equal(await p.locator('form[action*="Receive"]:has(input[name="issue"][value="12"])').count(),0);
  }
  if(name==='demo.doisoat'){
   await p.goto(base+'/Books');await layout(p,'books');
   assert.ok(await p.locator('.ledger-entry').count());
   await p.locator('.ledger-entry summary').first().click();
   assert.ok(await p.locator('.ledger-entry table').first().isVisible());
  }
  if(name==='operator'){
   await p.setViewportSize({width:390,height:844});
   await p.getByRole('button',{name:'Mở menu'}).click();
   const drawer=p.locator('#navigation');
   await drawer.getByText('Xuất kho',{exact:true}).click();
   await p.screenshot({path:path.join(out,'operator-menu-390.png')});
   await drawer.getByRole('link',{name:'Soạn theo đợt'}).click();
   await p.waitForURL(url=>url.pathname==='/DepartmentBatches');
   await layout(p,'batches');
   const shortage=p.locator('main a[href*="/Supply?"]').first();
   if(await shortage.count()){
    await shortage.click();
    assert.equal(await p.locator('[data-supply]').count(),1);
   }
  }
 }catch(e){failures.push([name,e.message.slice(0,360)]);}
 finally{if(p)await p.close();}
}
console.log(JSON.stringify({failures,axe:evidence.axe,pageErrors:evidence.pageErrors}).slice(0,2100));
fs.writeFileSync(path.join(out,'report.json'),JSON.stringify({...evidence,failures},null,2));
assert.equal(failures.length+evidence.axe.length+evidence.pageErrors.length,0);
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
