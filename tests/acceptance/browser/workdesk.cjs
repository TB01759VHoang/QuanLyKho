const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve((process.argv[2]!=='--review'&&process.argv[2])||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/workdesk-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
// Run on disposable upgrade QA with Seed-DashboardDemo.sql. Creates work and approvals.
(async()=>{
 browser=await chromium.launch({channel:'msedge',headless:true});
 let current;
 const go=async(p,url)=>{current=p;const r=await p.goto(base+url);assert.equal(r.status(),200,url);assert.ok(!p.url().includes('/Account/'),url)};
 const post=async(p,url,fields,expected=[302])=>{
  current=p;
  const token=await p.locator('input[name=__RequestVerificationToken]').first().inputValue();
  const r=await p.request.post(base+url,{form:{...fields,__RequestVerificationToken:token},maxRedirects:0});
  if(!expected.includes(r.status()))throw Error(url+' '+r.status()+' '+(await r.text()).slice(0,230));
  return r.headers().location||'';
 };
 const denied=async(p,url)=>{const r=await p.request.get(base+url,{maxRedirects:0});assert.ok(r.status()===403||r.headers().location?.includes('Denied'),url)};
 try{
 let mgr;
 if(!process.argv.includes('--review')){
 const op=await login('operator');
 for(const url of ['/Products/Edit/9','/Purchases/Create','/Work/Finance','/Work/History','/Work/Delegations'])await denied(op,url);
 await go(op,'/Work/New?kind=SUPPLY&warehouseId=1&productId=3');await layout(op,'suggest');
 const ticket={kind:'SUPPLY',productId:3,quantity:13,warehouseId:1,reason:'QA thiếu giấy ở kho Hà Nội'};
 await post(op,'/Work/New',ticket);await post(op,'/Work/New',ticket);
 await post(op,'/Work/New',{...ticket,warehouseId:2},[403,302]);
 await go(op,'/Work');assert.equal(await op.getByText(ticket.reason,{exact:true}).count(),1);
 assert.equal(await op.locator('form[action*="/Work/Answer"]').count(),0);
 const buy=await login('demo.mua');await go(buy,'/Work');await layout(buy,'buy');
 const item=buy.locator('.work-ticket').filter({hasText:ticket.reason}).first();
 const answer=await item.locator('form').getAttribute('action');
 await post(buy,answer,{answer:'QA Đã kiểm tra nguồn'});await post(buy,answer,{answer:'Không ghi đè'});
 await go(op,'/Work');assert.match(await op.innerText('main'),/QA Đã kiểm tra nguồn/);
 console.log('PASS operator restrictions, replenishment, duplicate handling and buyer reply');
 const acc=await login('demo.doisoat');
 await go(acc,'/Work/Finance');await layout(acc,'finance');
 const file=await acc.request.get(base+'/Work/Finance?excel=true&state=ALL');
 assert.equal((await file.body()).subarray(0,2).toString(),'PK');
 await denied(acc,'/Work/Finance?warehouseId=2');
 await denied(acc,'/Counts/Create');await denied(acc,'/Purchases/Create');
 await go(acc,'/Work/New?kind=VARIANCE&warehouseId=1&postingId=6');
 await post(acc,'/Work/New',{warehouseId:1,kind:'VARIANCE',postingId:6,reason:'QA chứng từ số 6'});
 mgr=await login('manager');await go(mgr,'/Work');
 const variance=mgr.locator('.work-ticket').filter({hasText:'QA chứng từ số 6'}).first();
 await post(mgr,await variance.locator('form').getAttribute('action'),{answer:'Đã chuyển xem xét theo biên bản QA'});
 await go(acc,'/Work');assert.match(await acc.innerText('main'),/biên bản QA/);
 console.log('PASS accounting read-only stock, XLSX, scope, discrepancy handoff');
 }else mgr=await login('manager');
 const lead=await login('huyen.ketoan'),sub=await login('mai.ketoan'),employee=await login('linh.ketoan');
 await go(lead,'/Work/Delegations');
 await post(lead,'/Work/Assign',{department:1,reviewer:9,days:2,reason:'Sai phòng'},[403,302]);
 await post(lead,'/Work/Assign',{department:2,reviewer:9,days:2,starts:new Date(Date.now()+3*86400000).toISOString().slice(0,10),reason:'QA hẹn trước'});
 await go(lead,'/Work/Delegations');
 assert.match(await lead.innerText('main'),/Chưa bắt đầu/);
 await post(lead,'/Work/Assign',{department:2,revoke:await lead.locator('button[name=revoke]').first().getAttribute('value')});
 await post(lead,'/Work/Assign',{department:2,reviewer:9,days:2,reason:'QA ủy quyền trong ca'});
 await go(lead,'/Work/Delegations');await layout(lead,'delegations');
 const revoke=await lead.locator('button[name=revoke]').first().getAttribute('value');
 const create=async(p,product,name)=>{
  await go(p,'/DepartmentRequests/Create');await p.selectOption('#WarehouseId','1');
  await p.selectOption('#product-0',String(product));await p.fill('#qty-0','2');
  await p.fill('#Purpose',name);
  await p.click('button[value=submit]');await p.waitForURL(/Details\/\d+/);
  return p.url().match(/Details\/(\d+)/)[1];
 };
 const own=await create(sub,3,'QA không tự duyệt');
 const id=await create(employee,5,'QA duyệt gộp');
 const grouped=await create(employee,7,'QA duyệt phiếu thứ hai');
 const other=await create(employee,3,'QA kiểm tra thu hồi');
 const exception=await create(employee,6,'QA ngoại lệ thiếu hàng');
 await go(sub,'/Work/Review');await layout(sub,'review');
 const pick=(p,id)=>p.locator('input[name=selected][value^="'+id+':"]');
 assert.equal(await pick(sub,own).count(),0);
 assert.equal(await pick(sub,exception).count(),0);
 assert.match(await sub.innerText('main'),/QA ngoại lệ thiếu hàng/);
 const key=await pick(sub,id).inputValue(),old=await pick(sub,other).inputValue();
 await post(sub,'/Work/Approve',{selected:key,confirmed:false},[400]);
 await pick(sub,id).check();await pick(sub,grouped).check();
 await sub.locator('input[name=confirmed]').check();
 await sub.locator('form[action*="/Work/Approve"] button').click();
 assert.match(await sub.innerText('main'),/Đã duyệt 2\/2/);
 await go(employee,'/DepartmentRequests/Details/'+grouped);
 assert.equal(await employee.locator('[data-request-status]').getAttribute('data-request-status'),'DEPARTMENT_APPROVED');
 await post(sub,'/Work/Approve',{selected:key,confirmed:true});
 await post(lead,'/Work/Assign',{department:2,revoke});
 await post(sub,'/Work/Approve',{selected:old,confirmed:true});
 await go(sub,'/Work/Review');assert.equal(await pick(sub,other).count(),0);
 await go(mgr,'/Work/Review');const next=await pick(mgr,id).inputValue();
 await post(mgr,'/Work/Approve',{selected:next,confirmed:true});
 await go(employee,'/DepartmentRequests/Details/'+id);
 assert.equal(await employee.locator('[data-request-status]').getAttribute('data-request-status'),'APPROVED');
 await go(employee,'/DepartmentRequests/Details/'+other);
 assert.equal(await employee.locator('[data-request-status]').getAttribute('data-request-status'),'SUBMITTED');
 console.log('PASS delegation, no self-approval, shortage exceptions, review stages, stale replay, immediate revocation');
 const solo=await login('bao.kythuat');
 const blocked=await create(solo,5,'QA tìm người duyệt thay');
 assert.equal(await solo.locator('[data-request-status]').getAttribute('data-request-status'),'DRAFT');
 assert.match(await solo.innerText('main'),/thiếu người duyệt/);
 const admin=await login('admin');
 await go(admin,'/Work');
 assert.equal(await admin.locator('a[href="/DepartmentRequests/Details/'+blocked+'"]').count(),1);
 console.log('PASS missing reviewer kept in draft and escalated');
 await go(admin,'/Administration/Role');
 const role='QA nhật ký '+Date.now();
 await post(admin,'/Administration/Role',{Name:role,PermissionCodes:'CATALOG_READ'});
 await go(admin,'/Work/History');
 assert.match(await admin.innerText('main'),new RegExp(role));
 console.log('PASS permission history');
 await go(admin,'/Work/History');await layout(admin,'history');
 await go(admin,'/Work');await layout(admin,'admin');
 assert.equal(await admin.locator('main a[href*="/Work/History"]').count(),1);
 } catch(e){if(current)console.log(current.url(),(await current.innerText('main').catch(()=>'' )).slice(0,420));throw e}
 finally{fs.writeFileSync(path.join(out,'work.json'),JSON.stringify({...evidence,failures},null,2));await browser.close();}
 console.log(JSON.stringify({...evidence,failures}).slice(0,1100));
 assert.equal(failures.length+evidence.axe.length+evidence.pageErrors.length,0);
})().catch(e=>{console.error(e);process.exitCode=1;});
