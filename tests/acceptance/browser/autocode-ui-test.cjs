const {chromium}=require(process.argv[2]);const assert=require('node:assert/strict');const fs=require('node:fs');
(async()=>{const b=await chromium.launch({headless:true,executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'});
try{const p=await b.newPage(),u='http://127.0.0.1:51863',tag=Date.now(),result={},errors=[];p.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
const go=path=>p.goto(u+path);const label=(s)=>p.getByLabel(s,{exact:true});const button=s=>p.getByRole('button',{name:s,exact:true});
const save=async(text,prefix)=>{await button(text).click();await p.waitForLoadState('networkidle');const h=await p.locator('#main h1').innerText();assert.match(h,prefix==='CK'?/^Chuyển kho · CK-\d{8}-\d+$/:new RegExp('^'+prefix+'-'));return p.url();};
const editDocument=async(field,qty,text,prefix)=>{
 const original=await p.locator('#main h1').innerText();
 await p.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
 await p.getByRole('spinbutton',{name:field,exact:true}).fill(qty);
 await save(text,prefix);
 assert.equal(await p.locator('#main h1').innerText(),original);
 await p.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
 assert.equal(Number(await p.getByRole('spinbutton',{name:field,exact:true}).inputValue()),Number(qty));
 await p.goBack();await p.getByRole('heading',{name:original,exact:true}).waitFor();
};
const formData=()=>p.locator('#main form[method="post"]').first().evaluate(f=>Object.fromEntries(new FormData(f)));
await go('/Account/Login');await label('Tên đăng nhập').fill('admin');await label('Mật khẩu').fill(process.env.QLK_TEST_PASSWORD);await button('Đăng nhập').click();await p.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
for(const kind of ['suppliers','customers']){await go('/Partners/Edit?kind='+kind);assert.equal(await label(kind==='suppliers'?'Mã nhà cung cấp':'Mã đối tác').getAttribute('readonly'),'');await label(kind==='suppliers'?'Tên nhà cung cấp':'Tên đối tác').fill('Tự động '+kind+' '+tag);await button(kind==='suppliers'?'Lưu nhà cung cấp':'Lưu đối tác').click();await p.waitForLoadState('networkidle');const code=new URL(p.url()).searchParams.get('search');assert.match(code,kind==='suppliers'?/^NCC-\d{6,}$/:/^KH-\d{6,}$/);result[kind]=code;}
await go('/Products/Edit');await label('Tên sản phẩm').fill('Tự động '+tag);await label('Nguồn hàng').selectOption('DOMESTIC');await label('Nước sản xuất').fill('Việt Nam');await label('Danh mục').selectOption({index:1});await label('Đơn vị cơ sở').selectOption({index:1});await label('Giá niêm yết').fill('200000');await button('Lưu sản phẩm').click();await p.waitForLoadState('networkidle');result.product=new URL(p.url()).searchParams.get('search');assert.match(result.product,/^SP-\d{6,}$/);
await p.getByRole('link',{name:'Sửa '+result.product,exact:true}).click();const productEdit=p.url();let data=await formData();data.Code='TAMPERED';data.Name='Đã sửa '+tag;const edit=await p.request.post(productEdit,{form:data});assert.equal(edit.status(),200);await p.goto(productEdit);assert.equal(await label('Mã SKU').inputValue(),result.product);
await label('Tên sản phẩm').fill('Kiểm tra sửa SKU '+tag);await button('Lưu sản phẩm').click();
await p.goto(productEdit);assert.equal(await label('Tên sản phẩm').inputValue(),'Kiểm tra sửa SKU '+tag);result.productEdit=true;
await go('/Warehouses/Edit');await label('Tên kho').fill('Kho tự động '+tag);await button('Lưu kho').click();await p.waitForLoadState('networkidle'); // warehouse heading is its name
const warehouseId=p.url().split('/').pop();
await p.getByRole('link',{name:'Sửa kho',exact:true}).click();
await label('Tên kho').fill('Kho đã sửa '+tag);await button('Lưu kho').click();
await p.getByRole('heading',{name:'Kho đã sửa '+tag,exact:true}).waitFor();
assert.equal(p.url().split('/').pop(),warehouseId);result.warehouseEdit=true;
await label('Tên khu mới').fill('Khu hàng');await button('Thêm khu').click();await label('Khu của kệ mới').selectOption({index:1});await button('Thêm kệ').click();await p.locator('a').filter({hasText:'Thêm ô'}).first().click();await label('Kệ').selectOption({index:1});await button('Lưu vị trí').click();await p.waitForLoadState('networkidle');result.locationCreated=true;
await go('/Purchases/Create');assert.equal(await label('Mã đơn').inputValue(),'');await label('Nhà cung cấp').selectOption({label:'QA-SUP · QA Supplier'});await label('Kho nhận').selectOption({label:'QA-A · Kho thử A'});
await p.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});await p.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('12');await p.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
data=await formData();data.Code='FORGED-CODE';const token=data.__RequestVerificationToken;
const requests=await Promise.all(Array.from({length:12},()=>p.request.post(u+'/Purchases/Create',{form:data})));
const orderUrls=[];for(const response of requests){assert.equal(response.status(),200);const html=await response.text();const m=html.match(/<h1[^>]*>(DM-\d{8}-\d+)<\/h1>/);assert.ok(m,'Missing generated purchase code');orderUrls.push(response.url());}
assert.equal(new Set(orderUrls).size,12);result.concurrentOrders=12;
await p.goto(orderUrls[0]);result.purchase=await p.locator('h1').innerText();await p.getByRole('link',{name:'Sửa đơn nháp',exact:true}).click();data=await formData();data.Code='FORGED-EDIT';await p.request.post(p.url(),{form:data});await p.goto(orderUrls[0]);assert.equal(await p.locator('h1').innerText(),result.purchase);assert.equal(await button('Duyệt đơn mua').count(),0,'The author must not approve a purchase');
const reviewer=await b.newPage();
reviewer.on('response',r=>{if(r.status()>=500)errors.push(r.url())});
await reviewer.goto(u+'/Account/Login');
await reviewer.getByLabel('Tên đăng nhập',{exact:true}).fill('manager');
await reviewer.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await reviewer.getByRole('button',{name:'Đăng nhập',exact:true}).click();
await reviewer.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
await reviewer.goto(orderUrls[0]);
await reviewer.getByRole('button',{name:'Duyệt đơn mua',exact:true}).click();
await reviewer.locator('[data-status="APPROVED"]').first().waitFor();
await reviewer.close();
await p.goto(orderUrls[0]);
result.independentPurchaseApproval=true;
await p.getByRole('link',{name:'Lập phiếu nhập',exact:true}).click();await p.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('11');await p.getByRole('combobox',{name:'Vị trí dòng 1',exact:true}).selectOption({label:'QA-A1'});const importUrl=await save('Lưu phiếu chờ kiểm','PN');await editDocument('Số nhận dòng 1','12','Lưu phiếu chờ kiểm','PN');result.importEdit=true;await button('Điền tất cả đạt').click();assert.equal(await p.locator('[data-inspection-quantity]').first().inputValue(),'12');await Promise.all([p.waitForResponse(r=>r.url().includes('/Imports/Inspect/')&&r.status()===302),button('Lưu biên bản kiểm').click()]);await button('Xác nhận chốt nhập').click();await p.locator('[data-status="COMPLETED"]').waitFor();result.import=await p.locator('h1').innerText();
await go('/Sales/Create');await label('Khách hàng').selectOption({index:1});await label('Kho xuất').selectOption({label:'QA-A · Kho thử A'});await p.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});await p.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');await p.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('150');await save('Lưu đơn bán nháp','DB');await button('Duyệt đơn bán').click();await p.getByRole('link',{name:'Lập phiếu xuất',exact:true}).click();await p.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill('2');await p.getByRole('combobox',{name:'Ô nguồn dòng 1',exact:true}).selectOption({index:1});const exportUrl=await save('Lưu phiếu chờ chốt','PX');await editDocument('Số xuất dòng 1','3','Lưu phiếu chờ chốt','PX');result.exportEdit=true;await button('Xác nhận chốt xuất').click();await p.locator('[data-status="COMPLETED"]').waitFor();result.export=await p.locator('h1').innerText();
await p.getByRole('link',{name:'Lập đợt giao',exact:true}).click();await p.locator('#Method').selectOption('CARRIER');
  await p.locator('#Carrier').fill('Vận chuyển QA');
  await p.locator('#Phone').fill('0900000011');
  await p.locator('#Planned').fill(new Date(Date.now()+172800000).toISOString().slice(0,16));
await label('Địa chỉ giao').fill('Địa chỉ kiểm tra tự sinh mã');await p.getByRole('spinbutton',{name:'Số giao dòng 1',exact:true}).fill('3');await button('Xác nhận đợt giao').click();await p.waitForLoadState('networkidle');assert.ok(await p.getByRole('heading',{name:/^GH-\d{8}-/}).count());await p.getByRole('button',{name:/^Xác nhận bàn giao GH-/}).click();
await label('Người nhận hoặc số biên bản').fill('QA-RECEIVER-01');
await p.getByRole('button',{name:/^Đã giao GH-/}).click();
await p.locator('[data-status="DELIVERED"]').first().waitFor();
result.delivery=true;
for(const [kind,source] of [['customer',exportUrl],['supplier',importUrl]]){await go('/Returns/Create?kind='+kind+'&sourceId='+source.split('/').pop());await p.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('1');await p.getByRole('combobox',{name:'Ô trả dòng 1',exact:true}).selectOption({label:'QA-A1'});await save('Lưu phiếu trả',kind==='customer'?'TK':'TN');
await editDocument('Số trả dòng 1','2','Lưu phiếu trả',kind==='customer'?'TK':'TN');result[kind+'ReturnEdit']=true;}
await go('/Transfers/Create');const a=await p.locator('#from option').filter({hasText:'QA-A ·'}).getAttribute('value'),to=await p.locator('#to option').filter({hasText:'QA-B ·'}).getAttribute('value');await go('/Transfers/Create?fromWarehouseId='+a+'&toWarehouseId='+to);const src=p.getByRole('combobox',{name:'SKU nguồn dòng 1',exact:true});await src.selectOption(await src.locator('option').filter({hasText:'QA-PROD / QA-A1'}).getAttribute('value'));await p.getByRole('combobox',{name:'Ô đích dòng 1',exact:true}).selectOption({label:'QA-B1'});await p.getByRole('spinbutton',{name:'Số chuyển dòng 1',exact:true}).fill('1');await save('Lưu phiếu chuyển','CK');
await go('/Counts/Create?warehouseId='+a);for(const row of await p.locator('tbody tr').all()){const qty=Number(await row.locator('td').nth(2).innerText());const target=(await row.locator('td').first().innerText()).includes('QA-PROD');await row.getByRole('spinbutton').fill(String(qty+(target?1:0)));}await save('Lưu phiên kiểm kê','KK');await label('Lý do duyệt').fill('Kiểm thử mã điều chỉnh tự động');await button('Duyệt kiểm kê').click();await button('Xác nhận chốt kiểm kê').click();await p.locator('[data-status="CLOSED"]').waitFor();assert.ok(await p.getByRole('heading',{name:/Điều chỉnh DC-\d{8}-/}).count());result.adjustment=true;
assert.deepEqual(errors,[]);fs.writeFileSync('autocode-results.json',JSON.stringify({passed:true,...result},null,2));console.log(JSON.stringify({passed:true,...result}));
}finally{await b.close();}})().catch(e=>{console.error(e);process.exitCode=1});



