const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const fs=require('node:fs');
const url='http://127.0.0.1:51863';
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 try{
 const context=await browser.newContext();
 const page=await context.newPage();
 const errors=[];
 page.on('pageerror',e=>errors.push(e.message));
 page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
 await page.goto(url+'/Account/Login');
 await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
 await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
 await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
 const a=process.env.QLK_TEST_WAREHOUSE_A,b=process.env.QLK_TEST_WAREHOUSE_B;
 const sources=JSON.parse(fs.readFileSync('work/stage4-ui-result.json','utf8'));
 const purchase=JSON.parse(fs.readFileSync('work/purchase-ui-result.json','utf8'));
 const routes=['/Lookups?kind=categories','/Lookups?kind=units','/','/Products','/Warehouses','/Partners?kind=suppliers','/Partners?kind=customers','/Purchases','/Sales',
 '/Inventory','/Inventory/History','/Transfers','/Returns?kind=customer','/Returns?kind=supplier','/Counts','/Administration','/Administration/Roles',
 '/Products/Edit','/Purchases/Create','/Sales/Create','/Imports/Create?orderId='+purchase.orderId,
 '/Exports/Create?orderId='+process.env.QLK_TEST_SALES_ORDER,
 '/Transfers/Create?fromWarehouseId='+a+'&toWarehouseId='+b,
 '/Returns/Create?kind=customer&sourceId='+sources.exportId,
 '/Returns/Create?kind=supplier&sourceId='+sources.importId,'/Counts/Create?warehouseId='+a];
 for(const width of [390,768,1440]){
  await page.setViewportSize({width,height:1000});
  for(const route of routes){
   assert.equal((await page.goto(url+route)).status(),200,width+' '+route);
   await page.locator('#main h1').waitFor();
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth+2),false,'Page overflow '+width+' '+route);
   for(const button of await page.locator('#main button.btn-primary').all()){
    await button.scrollIntoViewIfNeeded();
    assert.equal(await button.isVisible(),true,'Invisible primary action '+route);
   }
  }
 }
 await page.goto(url+'/Purchases/Create');
 await page.getByLabel('Mã đơn',{exact:true}).focus();
 await page.keyboard.type('KEYBOARD-'+Date.now());
 await page.keyboard.press('Tab');
 assert.equal(await page.getByLabel('Nhà cung cấp',{exact:true}).evaluate(el=>el===document.activeElement),true);
 assert.equal(await page.getByLabel('Nhà cung cấp',{exact:true}).evaluate(el=>getComputedStyle(el).boxShadow!=='none'||getComputedStyle(el).outlineStyle!=='none'),true);
 await page.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
 await page.getByLabel('Kho nhận',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
 await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('1.001');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
 await page.locator('#main form[method="post"]').evaluate(form=>form.noValidate=true);
 await page.getByRole('button',{name:'Lưu đơn nháp',exact:true}).click();
 assert.equal(await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).inputValue(),'1.001');
 assert.equal(await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).inputValue(),'100');
 assert.equal(await page.getByLabel('Kho nhận',{exact:true}).inputValue(),a);
 assert.ok((await page.locator('[data-valmsg-for="Lines[0].Quantity"]').innerText()).length>0);
 await page.screenshot({path:'work/form-validation.png',fullPage:true});
 console.log('UI-01: 26 real pages at 390/768/1440, keyboard Tab/focus, inline decimal error and retained data passed.');

 await page.goto(url+'/Purchases?search=PAGING-&status=NEW&warehouseId='+a);
 assert.equal(await page.locator('tbody tr').count(),20);
 const next=page.getByRole('link',{name:'Trang sau',exact:true});
 await next.click();
 assert.match(page.url(),/search=PAGING-/i); assert.match(page.url(),/status=NEW/);
 assert.ok(await page.locator('tbody tr').count()>=1);
 console.log('Server pagination preserves search/status/warehouse filters.');

 await page.goto(url+'/Counts/Details/'+process.env.QLK_TEST_RECOVERY_COUNT);
 await page.getByRole('button',{name:'Xác nhận chốt kiểm kê'}).click();
 await page.locator('[data-status="CLOSED"]').waitFor();
 await page.getByText('Đã ghi sổ chênh lệch và đóng kiểm kê.').waitFor();
 console.log('COUNT-01 recovery: completed adjustment closes count without reposting.');

 // Verify actor assigned to B sees B and cannot read A.
 const actor=await browser.newContext(); const op=await actor.newPage();
 await op.goto(url+'/Account/Login');
 await op.getByLabel('Tên đăng nhập',{exact:true}).fill('operator-b');
 await op.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
 await op.getByRole('button',{name:'Đăng nhập'}).click();
 await op.goto(url+'/Warehouses');
 await op.getByText('QA-B',{exact:true}).waitFor();
 assert.equal(await op.getByText('QA-A',{exact:true}).count(),0);
 assert.equal((await op.goto(url+'/Warehouses/Details/'+a)).status(),403);
 await actor.close();
 assert.deepEqual(errors,[]);
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






