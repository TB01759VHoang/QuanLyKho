// Run once against a fresh isolated New-UpgradeQa database with DemoQuickLogin.
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs');
const {chromium}=require(path.resolve('output/impeccable-ui-tools/node_modules/playwright'));
const base=process.env.QLK_DEPARTMENT_TEST_URL,run=process.env.QLK_ROLE_QA_ID;
assert.match(base,/^http:\/\/127\.0\.0\.1:\d+$/);assert.match(run,/^[a-f0-9]{32}$/);
const tomorrow=new Date(Date.now()+86400000+7*3600000).toISOString().slice(0,10);
const out=path.resolve('tests/acceptance/out/return-follow-'+run);
fs.mkdirSync(out,{recursive:true});
(async()=>{
const browser=await chromium.launch({channel:'msedge',headless:true});
const p=await browser.newPage(),errors=[],layout=[];
try{
p.setDefaultTimeout(9000);
p.on('dialog',d=>d.accept());
p.on('pageerror',e=>errors.push(e.message));
const go=async url=>{const r=await p.goto(new URL(url,base).href);assert.equal(r.status(),200,url)};
async function login(name){
 await go('/Account/Login');
 const r=await p.request.get(base+'/DemoAccounts');
 assert.equal(r.headers()['x-qlk-isolated-run'],run);
 const a=(await r.json()).find(x=>x.userName===name);
 await p.click('[data-demo-open]');await p.fill('#demo-account-search',name);
 await p.click('[data-demo-list] button[data-account-id="'+a.id+'"]');
 await Promise.all([p.waitForURL(base+'/'),p.click('[data-demo-login]')]);
}
async function inspect(label){
 for(const width of [1366,390]){
  await p.setViewportSize({width,height:850});
  const overflow=await p.evaluate(()=>document.documentElement.scrollWidth-innerWidth);
  await p.screenshot({path:path.join(out,label+'-'+width+'.png'),fullPage:true});
  if(!await p.evaluate(()=>!!window.axe))await p.addScriptTag({path:path.resolve('output/impeccable-ui-tools/node_modules/axe-core/axe.min.js')});
  const issues=await p.evaluate(async()=> (await axe.run(document,{runOnly:{type:'tag',values:['wcag2a','wcag2aa','wcag21aa']}})).violations.map(v=>[v.id,v.nodes.map(n=>n.target)]));
  layout.push({label,width,overflow,issues});
  if(issues.length||overflow)console.log(label,width,overflow,JSON.stringify(issues).slice(0,270));
 }
 await p.setViewportSize({width:1366,height:850});
}
const form=name=>p.locator('form[action*="/'+name+'"]').first();
async function submit(f,fields={},button='button'){
 const details=f.locator('xpath=ancestor::details[1]');
 if(await details.count()&&!await f.isVisible())await details.locator('summary').click();
 for(const [name,value] of Object.entries(fields)){
  const field=f.locator('[name="'+name+'"]');
  if(await field.evaluate(x=>x.tagName==='SELECT'))await field.selectOption(String(value));
  else await field.fill(String(value));
 }
 const [resp]=await Promise.all([p.waitForNavigation({waitUntil:'domcontentloaded'}),f.locator(button).first().click()]);
 assert.equal(resp.status(),200,(await p.locator('body').innerText()).slice(0,350));
}
const shown=async text=>assert.ok((await p.locator('main').innerText()).includes(text),'Missing '+text);
const token=()=>p.locator('input[name=__RequestVerificationToken]').first().inputValue();
async function post(url,data){
 return p.request.post(base+url,{maxRedirects:0,form:{...data,__RequestVerificationToken:await token()}});
}
async function create(kind,quantity,good=false){
 await go('/Returns/Create?kind='+kind+'&sourceId=1');
 const fields={Reason:good?'Khách đặt dư giấy, còn nguyên bao bì':kind==='customer'?'Khách trả giấy bị ẩm, đã cách ly':'Xuất trả giấy bị ẩm theo biên bản với nhà cung cấp','Lines[0].Quantity':quantity,'Lines[0].LocationId':good?1:3};
 if(kind==='customer')fields['Lines[0].Condition']=good?'GOOD':'DAMAGED';
 await submit(form('Returns/Create'),fields);
 assert.match(p.url(),/Details/);
 assert.equal(await p.locator('.return-follow').count(),0);
 await submit(form('Returns/Post'));
 await shown('Hoàn tiền và đổi hàng');
 return p.url();
}
const newKey=()=>require('node:crypto').randomUUID();
await login('admin');
if(process.argv.includes('--demo')){
 await create('customer',3,true);
 const customer=await create('customer',4);
 const line=await form('Returns/Refund').locator('[name=line]').inputValue();
 await submit(form('Returns/Refund'),{quantity:2,amount:150000,reason:'Thỏa thuận hoàn tiền hai ram giấy bị ẩm'});
 await shown('Chờ hoàn tiền');
 const supplier=await create('supplier',4);
 await submit(form('Returns/LinkDamage'),{quantity:2,other:line});
 await shown('Đã liên kết 2');
 await submit(form('Returns/Refund'),{quantity:1,amount:68000,reason:'Nhà cung cấp đồng ý hoàn tiền một ram giấy'});
 await shown('Chờ hoàn tiền');
 await go('/Returns/Details/1?kind=supplier');
 await submit(form('Returns/Exchange'),{quantity:2,due:tomorrow,reason:'Nhà cung cấp xác nhận đổi hai ram giấy'});
 await submit(form('Returns/MatchReceipt'),{quantity:1,receipt:15});
 await shown('Đã nhập bù 1');await shown('Chờ nhập bù');
 await go(customer);await shown('Đã liên kết 2');
 assert.equal(await form('Returns/Exchange').count(),1);
 await go('/Returns?kind=customer&follow=refund');assert.equal(await p.locator('tbody tr').count(),1);
 await go('/Returns?kind=supplier&follow=refund');assert.equal(await p.locator('tbody tr').count(),1);
 console.log('PASS ready for manual testing',customer,supplier);
 return;
}
const customer=await create('customer',4);
await shown('Chưa đủ hàng tốt');
const line=await form('Returns/Refund').locator('[name=line]').inputValue();
const id=Number(new URL(customer).pathname.split('/').pop());
const refundPath='/Returns/Refund/'+id+'?kind=customer';
const amount={line,quantity:2,amount:150000,reason:'Hoàn hai sản phẩm',key:newKey()};
await post(refundPath,{...amount,amount:999999999});await go(customer);
await shown('vượt giá trị gốc');
await submit(form('Returns/Refund'),{quantity:2,amount:150000,reason:amount.reason});
await shown('Chờ hoàn tiền');
assert.equal((await post('/Returns/Exchange/'+id+'?kind=customer',{line,quantity:3,reason:'Vượt số lượng',bin:1})).status(),409);
await inspect('refund-pending');
const refundId=await p.locator('[data-refund]').first().getAttribute('data-refund');
await post('/Returns/ResolveRefund/'+id+'?kind=customer',{refund:refundId,decision:'PAID',evidence:'QA-BLOCK-01'});
await go(customer);
assert.equal(await p.locator('form:has(button[value=PAID])').count(),0);
await p.context().clearCookies();await login('demo.doisoat');await go(customer);
await submit(form('Returns/ResolveRefund'),{evidence:'QA-HOAN-01'},'button[value=PAID]');
await shown('QA-HOAN-01');
await p.context().clearCookies();await login('admin');
// The demo's normal bin is empty. Quarantined returns cannot be used to replace goods.
await create('customer',2,true);
await go(customer);
await submit(form('Returns/Exchange'),{quantity:2,bin:1,reason:'Đổi hai sản phẩm'});
assert.match(p.url(),/Exports\/Details/);const replacement=p.url();
await go(customer);await shown('Chờ chốt xuất bù');
await go(replacement);await submit(form('Exports/Post'));
await go(customer);await shown('Đã chốt xuất bù');await shown('Đã đổi 2');
console.log('PASS posted exchange, customer refund, money and quantity caps');
const supplier=await create('supplier',4);
const sid=Number(new URL(supplier).pathname.split('/').pop());
const supplierLine=await form('Returns/LinkDamage').locator('[name=line]').inputValue();
await submit(form('Returns/LinkDamage'),{quantity:3,other:line});
await shown('Đã liên kết 3');
await go(customer);await shown('Đã liên kết 3');
await post('/Returns/LinkDamage/'+id+'?kind=customer',{line,other:supplierLine,quantity:2,key:newKey()});
await go(customer);await shown('vượt số lượng');
await submit(form('Returns/LinkDamage'),{quantity:1,other:supplierLine});
await inspect('customer-done');
await go(supplier);await shown('Đã liên kết 1');
await submit(form('Returns/Exchange'),{quantity:4,due:tomorrow,reason:'Chờ bổ sung hàng mới'});
await shown('Chờ nhập bù');
await submit(form('Returns/StopExchange'),{reason:'Nhà cung cấp chuyển sang hoàn tiền'});
await shown('Đã dừng đổi phần còn lại');
await submit(form('Returns/Refund'),{quantity:4,amount:180000,reason:'Nhận hoàn'});
await submit(p.locator('form:has(button[value=CANCELLED])').filter({has:p.locator('input[name=refund]')}).first(),{evidence:'Điều chỉnh số tiền'},'button[value=CANCELLED]');
await shown('Đã hủy');
const supplierRefund='/Returns/Refund/'+sid+'?kind=supplier';
const planned={line:supplierLine,quantity:4,amount:200000,reason:'Nhận hoàn',key:newKey()};
await Promise.all([post(supplierRefund,planned),post(supplierRefund,planned)]);
await go(supplier);
assert.equal(await p.locator('[data-refund]').count(),2);
await p.context().clearCookies();await login('demo.doisoat');await go(supplier);
await submit(form('Returns/ResolveRefund'),{evidence:'qa-hoan-01'},'button[value=PAID]');
await shown('Mã giao dịch đã được xác nhận');
await submit(form('Returns/ResolveRefund'),{evidence:'QA-THU-01'},'button[value=PAID]');
await shown('QA-THU-01');
console.log('PASS two-way damage trace, partial allocation, cancellation, duplicate submit, supplier refund');
await p.context().clearCookies();await login('admin');
const first='/Returns/Details/1?kind=supplier';
await go(first);
await submit(form('Returns/Exchange'),{quantity:2,due:tomorrow,reason:'Nhập bù theo thỏa thuận'});
await shown('Chờ nhập bù');
const entry=await form('Returns/MatchReceipt').locator('[name=entry]').inputValue();
await post('/Returns/MatchReceipt/1',{entry,receipt:1,quantity:1,key:newKey()});
await go(first);await shown('Kiểm tra lại cam kết');
await submit(form('Returns/MatchReceipt'),{quantity:1,receipt:15});
await shown('Đã nhập bù 1');await shown('Chờ nhập bù');
await inspect('partial');
await submit(form('Returns/MatchReceipt'),{quantity:1,receipt:15});
await shown('Đã nhập bù đủ');
await post('/Returns/MatchReceipt/1',{entry,receipt:15,quantity:1,key:newKey()});
await go(first);await shown('Kiểm tra lại cam kết');
await go('/Returns?kind=supplier&follow=linked');
assert.equal(await p.locator('tbody tr').count(),1);
await inspect('list');
await go('/Returns?kind=supplier&follow=exchange');
assert.equal(await p.locator('tbody tr').count(),0);
console.log('PASS posted supplier receipt, partial then full, list filters');
await p.context().clearCookies();await login('operator-b');
assert.ok([302,403].includes((await post(refundPath,amount)).status()));
assert.ok([302,403].includes((await p.request.get(customer,{maxRedirects:0})).status()));
await p.context().clearCookies();await login('operator');
assert.ok([302,403].includes((await post('/Returns/ResolveRefund/'+id+'?kind=customer',{refund:1,decision:'PAID',evidence:'Không được phép'})).status()));
console.log('PASS warehouse and permission boundaries');
fs.writeFileSync(path.join(out,'report.json'),JSON.stringify({layout,errors},null,2));
assert.deepEqual(errors,[]);assert.ok(layout.every(l=>!l.overflow&&!l.issues.length));
console.log('PASS '+layout.length+' layouts');
}catch(e){console.error(p.url(),(await p.locator('body').innerText()).split('Không gian demo').pop().slice(0,800));throw e}
finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
