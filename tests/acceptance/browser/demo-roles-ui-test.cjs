const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const fs=require('node:fs');
const url=process.env.QLK_DEMO_URL||'http://127.0.0.1:51864';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
 const errors=[],actors={};
 for(const name of ['admin','manager','operator','operator-b']){
  const context=await browser.newContext({viewport:{width:1440,height:1000}});
  const page=await context.newPage();
  page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
  await page.goto(url+'/Account/Login');
  await page.getByLabel('Tên đăng nhập',{exact:true}).fill(name);
  await page.getByLabel('Mật khẩu',{exact:true}).fill('123456');
  await page.getByRole('button',{name:'Đăng nhập'}).click();
  await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
  actors[name]=page;
 }
 const admin=actors['admin'],manager=actors['manager'],staff=actors['operator'],other=actors['operator-b'];
 const status=async(page,path,expected)=>assert.equal((await page.goto(url+path)).status(),expected,path);
 const post=async(page,path,form={})=>{
  const token=await page.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  return page.request.post(url+path,{form:{...form,__RequestVerificationToken:token}});
 };
 await status(admin,'/Administration',200);
 for(const page of [manager,staff,other]) await status(page,'/Administration',403);
 for(const [page,allowed,denied] of [[staff,'QA-A','QA-B'],[other,'QA-B','QA-A']]){
  await page.goto(url+'/Warehouses');
  await page.getByText(allowed,{exact:true}).waitFor();
  assert.equal(await page.getByText(denied,{exact:true}).count(),0);
 }
 await manager.goto(url+'/Warehouses');
 await manager.getByText('QA-A',{exact:true}).waitFor(); await manager.getByText('QA-B',{exact:true}).waitFor();
 await staff.goto(url+'/Purchases/Create');
 const a=await staff.getByLabel('Kho nhận',{exact:true}).locator('option').filter({hasText:'QA-A ·'}).getAttribute('value');
 assert.equal(await staff.getByLabel('Kho nhận',{exact:true}).locator('option').filter({hasText:'QA-B ·'}).count(),0);
 await other.goto(url+'/Purchases/Create');
 const b=await other.getByLabel('Kho nhận',{exact:true}).locator('option').filter({hasText:'QA-B ·'}).getAttribute('value');
 await status(staff,'/Warehouses/Details/'+b,403);
 await status(other,'/Warehouses/Details/'+a,403);
 await status(staff,'/Sales/Create',403);
 await status(staff,'/Transfers/Create?fromWarehouseId='+a+'&toWarehouseId='+b,403);
 assert.equal((await post(staff,'/Warehouses/Edit/'+b,{Code:'ROLE-ILLEGAL',Name:'ROLE-ILLEGAL',IsActive:'true'})).status(),403);
 console.log('Four logins 123456 passed; Admin/Manager/Staff server permissions and warehouse A/B scope passed.');

 const tag=Date.now(),sku='ROLE-'+tag;
 await admin.goto(url+'/Products/Edit');
 await admin.getByLabel('Mã SKU',{exact:true}).fill(sku);
 await admin.getByLabel('Tên sản phẩm',{exact:true}).fill('Hàng test từng role '+tag);
 await admin.getByLabel('Danh mục',{exact:true}).selectOption({index:1});
 await admin.getByLabel('Đơn vị cơ sở',{exact:true}).selectOption({index:1});
 await admin.getByLabel('Giá niêm yết',{exact:true}).fill('200000');
 await admin.getByRole('button',{name:'Lưu sản phẩm'}).click();
 await staff.goto(url+'/Purchases/Create');
 await staff.getByLabel('Mã đơn',{exact:true}).fill('R-PO-'+tag);
 await staff.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
 await staff.getByLabel('Kho nhận',{exact:true}).selectOption(a);
 await staff.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:sku+' · Hàng test từng role '+tag});
 await staff.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('12');
 await staff.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
 await staff.getByRole('button',{name:'Lưu đơn nháp'}).click();
 const purchaseUrl=staff.url(),orderId=purchaseUrl.split('/').pop();
 assert.equal(await staff.getByRole('button',{name:'Duyệt đơn mua',exact:true}).count(),0);
 assert.equal((await post(staff,'/Purchases/Approve/'+orderId)).status(),403);
 await status(other,'/Purchases/Details/'+orderId,403);
 await manager.goto(purchaseUrl); await manager.getByRole('button',{name:'Duyệt đơn mua'}).click();
 await staff.goto(purchaseUrl); await staff.getByRole('link',{name:'Lập phiếu nhập',exact:true}).click();
 await staff.getByLabel('Mã phiếu nhập',{exact:true}).fill('R-IN-'+tag);
 await staff.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('12');
 await staff.getByRole('combobox',{name:'Vị trí dòng 1',exact:true}).selectOption({label:'QA-A1'});
 await staff.getByRole('button',{name:'Lưu phiếu chờ kiểm'}).click();
 const importUrl=staff.url(),importId=importUrl.split('/').pop();
 await staff.getByRole('spinbutton',{name:'Đạt dòng 1',exact:true}).fill('12');
 await staff.getByRole('button',{name:'Lưu biên bản kiểm'}).click();
 assert.equal(await staff.getByRole('button',{name:'Xác nhận chốt nhập'}).count(),0);
 assert.equal((await post(staff,'/Imports/Post/'+importId,{requestId:require('node:crypto').randomUUID()})).status(),403);
 await manager.goto(importUrl); await manager.getByRole('button',{name:'Xác nhận chốt nhập'}).click();
 await manager.getByText('Phiếu nhập đã được ghi sổ.').waitFor();
 console.log('Role handoff purchase12: staff creates/inspects, cannot approve/post; manager approves/posts.');

 await manager.goto(url+'/Sales/Create');
 await manager.getByLabel('Mã đơn bán',{exact:true}).fill('R-SO-'+tag);
 await manager.getByLabel('Khách hàng',{exact:true}).selectOption({label:'QA-CUST · QA Customer'});
 await manager.getByLabel('Kho xuất',{exact:true}).selectOption(a);
 await manager.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:sku+' · Hàng test từng role '+tag});
 await manager.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');
 await manager.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('150');
 await manager.getByRole('button',{name:'Lưu đơn bán nháp'}).click();
 const saleUrl=manager.url();
 await manager.getByRole('button',{name:'Duyệt đơn bán'}).click();
 await staff.goto(saleUrl); await staff.getByRole('link',{name:'Lập phiếu xuất',exact:true}).click();
 await staff.getByLabel('Mã phiếu xuất',{exact:true}).fill('R-OUT-'+tag);
 await staff.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill('3');
 await staff.getByRole('combobox',{name:'Ô nguồn dòng 1',exact:true}).selectOption({index:1});
 await staff.getByRole('button',{name:'Lưu phiếu chờ chốt'}).click();
 const exportUrl=staff.url(),exportId=exportUrl.split('/').pop();
 assert.equal((await post(staff,'/Exports/Post/'+exportId,{requestId:require('node:crypto').randomUUID()})).status(),403);
 await manager.goto(exportUrl);await manager.getByRole('button',{name:'Xác nhận chốt xuất'}).click();
 await manager.getByText('Phiếu xuất đã được ghi sổ.').waitFor();
 await staff.goto(exportUrl); await staff.getByRole('link',{name:'Lập đợt giao',exact:true}).click();
 await staff.locator('#Method').selectOption('CARRIER');
  await staff.locator('#Carrier').fill('Vận chuyển QA');
  await staff.locator('#Phone').fill('0900000011');
  await staff.locator('#Planned').fill(new Date(Date.now()+172800000).toISOString().slice(0,16));
 await staff.getByLabel('Địa chỉ giao',{exact:true}).fill('Địa chỉ test từng role');
 await staff.getByRole('spinbutton',{name:'Số giao dòng 1',exact:true}).fill('3');
 await staff.getByRole('button',{name:'Xác nhận đợt giao'}).click();
 await staff.getByRole('button',{name:/^Xác nhận bàn giao GH-/}).click();
  await staff.getByLabel('Người nhận hoặc số biên bản').fill('Biên nhận QA');
  await staff.getByRole('button',{name:/^Đã giao GH-/}).click();
 await staff.locator('[data-status="DELIVERED"]').waitFor();
 await manager.goto(url+'/Inventory?search='+sku);
 const cells=await manager.locator('tbody tr').first().locator('td').allTextContents();
 assert.equal(cells[0],'QA-A');assert.equal(cells[4],'9.00');
 await manager.screenshot({path:'demo-role-stock.png',fullPage:true});
 assert.deepEqual(errors,[]);
 fs.writeFileSync('demo-role-result.json',JSON.stringify({passed:true,accounts:Object.keys(actors),sku,orderId,importId,exportId,closingA:9,delivered:3},null,2));
 console.log('Role handoff sales10/export3/delivery3 passed; closing A=9; no HTTP500.');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});



