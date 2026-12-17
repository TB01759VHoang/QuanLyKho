const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
const {chromium}=require(path.resolve(process.argv[2]||'output/impeccable-ui-tools/node_modules/playwright'));
const axePath=path.resolve(process.argv[3]||'output/impeccable-ui-tools/node_modules/axe-core/axe.min.js');
const base=process.env.QLK_DEPARTMENT_TEST_URL||'http://127.0.0.1:52968';
if(!/^http:\/\/(127\.0\.0\.1|localhost):\d+$/.test(base))throw new Error('Use a local QA preview with DemoQuickLogin enabled.');
const out=path.resolve('tests/acceptance/out/retry-'+process.env.QLK_ROLE_QA_ID);fs.mkdirSync(out,{recursive:true});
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
// Only for a disposable upgrade QA instance with sample export #2.
(async()=>{
 browser=await chromium.launch({channel:'msedge',headless:true});
 let p;
 try{
  p=await login('admin');
  const go=async path=>assert.ok((await p.goto(base+path)).ok(),path);
  const post=async(path,form,expected=302)=>{
   const token=await p.locator('input[name=__RequestVerificationToken]').first().inputValue();
   const r=await p.request.post(base+path,{maxRedirects:0,form:{...form,__RequestVerificationToken:token}});
   if(r.status()!==expected)throw Error(path+' '+r.status()+' '+(await r.text()).slice(0,280));
  };
  await go('/Exports/Details/2');
  const pending=p.locator('form[action*="/Exports/Post"] input[name=requestId]');
  if(await pending.count())await post('/Exports/Post/2',{requestId:await pending.inputValue(),version:await p.locator('form[action*="/Exports/Post"] input[name=version]').inputValue()});
  await go('/Exports/Details/2');
  await go('/Deliveries/Create?exportId=2');
  const fields=await p.locator('.trip-form').evaluate(f=>Object.fromEntries(new FormData(f)));
  await post('/Deliveries/Create?exportId=2',{...fields,Method:'CARRIER',Carrier:'QA',Phone:'0900000011',Planned:new Date(Date.now()+86400000).toISOString().slice(0,16),
   intent:'confirm',Address:'Địa chỉ thử nghiệm','Lines[0].Quantity':2});
  await go('/Exports/Details/2');
  const statusForm=p.locator('form[action*="/Deliveries/Status/"]').first();
  const trip=await statusForm.getAttribute('action');
  const revision=()=>statusForm.locator('[name=revision]').inputValue();
  await post(trip,{status:'SHIPPING',revision:await revision()});
  await go('/Exports/Details/2');
  await post(trip,{status:'FAILED',revision:await revision(),reason:'Khách đề nghị hẹn ngày khác'});
  await go('/Sales/Details/2');
  assert.match(await p.innerText('main'),/Khách đề nghị hẹn ngày khác/);
  const f=p.locator('form[action*="/Dispatch/Retry/"]').first();
  const target=await f.getAttribute('action');
  const data={last:await f.locator('input[name=last]').inputValue(),retryOn:new Date(Date.now()+2*86400000).toISOString().slice(0,10),note:'Khách nhận tại cổng số 2'};
  await post(target,{...data,retryOn:'2000-01-01'},400);
  await post(target,data);
  await post(target,data,409);
  await go('/Dispatch');
  assert.match(await p.innerText('main'),/Khách nhận tại cổng số 2/);
  await go('/Sales/Details/2');
  assert.match(await p.innerText('main'),/Chờ kho giao lại/);
  const last=await f.locator('input[name=last]').inputValue();
  await go('/Exports/Details/2');
  await post(trip.replace('Status','Back'),{bin:3,reason:'Hàng về nguyên kiện'});
  await post(target,{...data,last},409);
  await go('/Sales/Details/2');
  assert.equal(await f.count(),0);
  assert.match(await p.innerText('main'),/Đã nhận về cách ly/);
  assert.deepEqual(evidence.pageErrors,[]);
  console.log('PASS failed trip, past date rejected, stale edit rejected, warehouse schedule, return to quarantine blocks retry');
 }catch(e){if(p)console.log(p.url(),(await p.innerText('main').catch(()=>'' )).slice(0,440));throw e}
 finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1;});
