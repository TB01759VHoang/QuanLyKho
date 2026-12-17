const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const fs=require('node:fs');
const url=process.env.QLK_DEMO_URL||'http://127.0.0.1:51864';
(async()=>{
 const browser=await chromium.launch({headless:true,executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'});
 const results=[],errors=[];
 try{
 const context=await browser.newContext({viewport:{width:1440,height:1000}});
 const page=await context.newPage();
 page.on('pageerror',e=>errors.push(e.message));page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
 await page.goto(url+'/Account/Login');
 await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
 await page.getByLabel('Mật khẩu',{exact:true}).fill('123456');
 await page.getByRole('button',{name:'Hiện mật khẩu',exact:true}).click();
 assert.equal(await page.locator('#Password').getAttribute('type'),'text');
 await page.getByRole('button',{name:'Ẩn mật khẩu',exact:true}).click();
 assert.equal(await page.locator('#Password').getAttribute('type'),'password');
 await page.getByRole('button',{name:'Đăng nhập',exact:true}).click();
 await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
 await page.waitForLoadState('networkidle');
 results.push('Password reveal and login');
 await page.keyboard.press('Control+k');
 await page.getByRole('dialog').waitFor();
 await page.getByLabel('Tìm màn hình hoặc sản phẩm',{exact:true}).fill('kiểm kê');
 await page.keyboard.press('ArrowDown');await page.keyboard.press('Enter');
 await page.getByRole('heading',{name:'Kiểm kê',exact:true}).waitFor();
 await page.keyboard.press('Control+k');await page.keyboard.press('Escape');
 assert.equal(await page.getByRole('dialog').isVisible(),false);
 await page.keyboard.press('Control+k');
 await page.getByLabel('Tìm màn hình hoặc sản phẩm',{exact:true}).fill('QA-PROD');
 await page.keyboard.press('Enter');
 await page.waitForURL(/Products\?search=QA-PROD/);
 assert.match(page.url(),/Products\?search=QA-PROD/);
 assert.equal(await page.locator('tbody tr').count(),1);
 results.push('Ctrl K, keyboard navigation, Escape and product lookup');

 await page.goto(url+'/Purchases/Create');
 await page.getByLabel('Mã đơn',{exact:true}).fill('UX-PREVIEW');
 await page.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
 await page.getByLabel('Kho nhận',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
 await page.getByLabel('Thu gọn lựa chọn sản phẩm theo mã hoặc tên',{exact:true}).fill('QA-PROD');
 const select=page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true});
 assert.equal(await select.locator('option').evaluateAll(options=>options.filter(o=>o.value&&!o.hidden).length),1);
 await select.selectOption({label:'QA-PROD · Hàng kiểm thử'});
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('2.5');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('12.34');
 assert.equal(await page.locator('[data-summary-total]').innerText(),'30,85');
 assert.ok((await page.locator('.workflow [aria-current="step"]').innerText()).includes('Lưu để duyệt'));
 await page.getByRole('button',{name:'Thêm dòng',exact:true}).click();
 await page.getByLabel('Thu gọn lựa chọn sản phẩm theo mã hoặc tên',{exact:true}).fill('');
 const other=page.getByRole('combobox',{name:'Sản phẩm dòng 2',exact:true});
 const otherValue=await other.locator('option').evaluateAll(options=>options.find(o=>o.value&& !o.text.includes('QA-PROD')).value);
 await other.selectOption(otherValue);
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 2',exact:true}).fill('1.01');
 assert.equal(await page.locator('[data-summary-total]').innerText(),'31,86');
 assert.equal(await page.locator('[data-summary-count]').innerText(),'2');
 await page.getByRole('button',{name:'Xóa dòng 1',exact:true}).click();
 assert.equal(await page.locator('#order-lines tbody tr').count(),1);
 assert.equal(await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).inputValue(),'1');
 assert.equal(await page.locator('[data-summary-total]').innerText(),'1,01');
 assert.equal(await page.getByRole('button',{name:'Xóa dòng 1',exact:true}).isDisabled(),true);
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('9007199254740993');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('1');
 assert.equal(await page.locator('[data-summary-total]').innerText(),'9.007.199.254.740.993,00');
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('2.5');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('12.34');
 await page.screenshot({path:'order-summary.png',fullPage:true});
 results.push('Product filtering, exact decimal preview, row add/remove/renumber, progress and total');

 await page.goto(url+'/Purchases');
 assert.equal(await page.getByLabel('Từ ngày UTC',{exact:true}).isVisible(),false);
 await page.getByText('Lọc theo khoảng ngày',{exact:true}).click();
 await page.getByLabel('Từ ngày UTC',{exact:true}).fill('2026-11-01');
 await page.getByLabel('Đến ngày UTC',{exact:true}).fill('2026-11-30');
 await page.getByRole('button',{name:'Lọc danh sách',exact:true}).click();
 assert.match(page.url(),/from=2026-11-01/);
 assert.equal(await page.getByLabel('Từ ngày UTC',{exact:true}).isVisible(),true);
 await page.getByRole('link',{name:'Xóa bộ lọc',exact:true}).click();assert.equal(new URL(page.url()).search,'');
 await page.goto(url+'/Help');
 await page.getByRole('heading',{name:'Làm việc cùng kho của bạn',exact:true}).waitFor();
 results.push('Advanced filters retained/cleared and real help navigation');

 await page.goto(url+'/');
 const pending=page.locator('a[href*="/Imports/Details/"]').first();
 if(await pending.count()){
  await pending.click();
  const button=page.getByRole('button',{name:'Điền tất cả đạt',exact:true});
  if(await button.count()){
   await button.click();
   for(const input of await page.locator('[data-inspection-quantity]').all())
    assert.equal(await input.inputValue(),await input.getAttribute('data-inspection-quantity'));

   const bad=await page.locator('input[name$=".BadQuantity"]').evaluateAll(inputs=>inputs.map(i=>i.value));
   assert.ok(bad.every(v=>v==='0'));
   results.push('One-click inspection fill without submitting');
  }
 }

 for(const width of [1366,1440,1920]){
  await page.setViewportSize({width,height:950});
  for(const route of ['/','/Purchases','/Purchases/Create','/Sales/Create','/Products','/Inventory','/Help']){
   assert.equal((await page.goto(url+route)).status(),200);
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+2),false,'Overflow '+width+' '+route);
  }
  if(width<992){
   await page.getByRole('button',{name:'Mở menu',exact:true}).click();
   await page.getByRole('link',{name:'Sản phẩm',exact:true}).waitFor({state:'visible'});
   await page.getByRole('button',{name:'Đóng menu',exact:true}).click();await page.locator('#navigation').waitFor({state:'hidden'});
  }
  await page.goto(url+'/');await page.screenshot({path:'workspace-'+width+'.png',fullPage:true});
 }
 results.push('Desktop 1366/1440/1920 pages, no horizontal overflow');
 await page.emulateMedia({reducedMotion:'reduce'});await page.goto(url+'/');
 assert.equal(await page.locator('.metric-card').first().evaluate(el=>getComputedStyle(el).transitionDuration),'0s');
 results.push('Reduced-motion support');
 for(const [name,allowed,denied] of [['operator','QA-A','QA-B'],['operator-b','QA-B','QA-A'],['manager','QA-A',null]]){
  const c=await browser.newContext();const p=await c.newPage();
  await p.goto(url+'/Account/Login');await p.getByLabel('Tên đăng nhập',{exact:true}).fill(name);await p.getByLabel('Mật khẩu',{exact:true}).fill('123456');
  await p.getByRole('button',{name:'Đăng nhập',exact:true}).click();await p.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
  await p.waitForLoadState('networkidle');
  await p.keyboard.press('Control+k');
  await p.getByLabel('Tìm màn hình hoặc sản phẩm',{exact:true}).fill('Tài khoản');
  assert.equal(await p.locator('#command-results a').filter({hasText:'Tài khoản'}).count(),0);
  await p.keyboard.press('Escape');await p.goto(url+'/Warehouses');
  await p.getByText(allowed,{exact:true}).waitFor();if(denied)assert.equal(await p.getByText(denied,{exact:true}).count(),0);
  await c.close();
 }
 results.push('Role-specific command menu and scoped warehouse lists');
 assert.deepEqual(errors,[]);
 fs.writeFileSync('experience-results.json',JSON.stringify({passed:true,results,errors},null,2));
 console.log(JSON.stringify({passed:true,checks:results},null,2));
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






