
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const page=await browser.newPage({viewport:{width:1440,height:1000}});
page.setDefaultTimeout(10000);
const errors=[];
page.on('response',response=>{if(response.status()>=500)errors.push(response.url());});
page.on('pageerror',e=>errors.push(e.message));
page.on('dialog',dialog=>dialog.accept());
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
const tag=Date.now().toString();
await page.goto(url+'/Products/Edit');
await page.getByLabel('Mã SKU',{exact:true}).fill('QA-NEW-'+tag);
await page.getByLabel('Tên sản phẩm',{exact:true}).fill('Sản phẩm mới '+tag);
await page.getByLabel('Danh mục',{exact:true}).selectOption({index:1});
await page.getByLabel('Đơn vị cơ sở',{exact:true}).selectOption({index:1});
await page.getByRole('button',{name:'Lưu sản phẩm'}).click();
await page.getByRole('link',{name:'Sửa QA-NEW-'+tag,exact:true}).click();
const productId=page.url().split('/').pop();
await page.getByLabel('Tên sản phẩm',{exact:true}).fill('Sản phẩm đã sửa '+tag);
await page.getByRole('button',{name:'Lưu sản phẩm'}).click();
await page.getByText('Sản phẩm đã sửa '+tag,{exact:true}).waitFor();
await page.goto(url+'/Products/Edit');
await page.getByLabel('Mã SKU',{exact:true}).fill('QA-NEW-'+tag);
await page.getByLabel('Tên sản phẩm',{exact:true}).fill('Trùng mã');
await page.getByLabel('Danh mục',{exact:true}).selectOption({index:1});
await page.getByLabel('Đơn vị cơ sở',{exact:true}).selectOption({index:1});
await page.getByRole('button',{name:'Lưu sản phẩm'}).click();
await page.getByText('Mã SKU đã tồn tại hoặc danh mục đã thay đổi.').first().waitFor();
await page.goto(url+'/Products/Edit/'+productId);
await page.getByLabel('Mã vạch mới',{exact:true}).fill('QA-BAR-'+tag);
await page.getByRole('button',{name:'Thêm mã vạch'}).click();
await page.getByRole('button',{name:'Xóa mã vạch QA-BAR-'+tag,exact:true}).waitFor();
await page.goto(url+'/Products?search=QA-BAR-'+tag);
await page.getByText('Sản phẩm đã sửa '+tag,{exact:true}).waitFor();
await page.goto(url+'/Products/Edit/'+productId);
await page.getByRole('button',{name:'Xóa mã vạch QA-BAR-'+tag,exact:true}).click();
await page.goto(url+'/Products?search=QA-NEW-'+tag);
await page.getByRole('button',{name:'Xóa QA-NEW-'+tag,exact:true}).click();
await page.goto(url+'/Products?search=QA-NEW-'+tag);
await page.getByText('Không tìm thấy sản phẩm phù hợp.').waitFor();
console.log('MD-01 duplicate SKU rejected; product CRUD and barcode lookup passed');

for(const kind of ['suppliers','customers']){
 await page.goto(url+'/Partners/Edit?kind='+kind);
 await page.getByLabel('Mã đối tác',{exact:true}).fill('Q'+tag);
 await page.getByLabel('Tên đối tác',{exact:true}).fill('Đối tác '+tag);
 await page.getByRole('button',{name:'Lưu đối tác'}).click();
 await page.getByRole('link',{name:'Sửa Q'+tag,exact:true}).click();
 await page.getByLabel('Tên đối tác',{exact:true}).fill('Đối tác sửa '+tag);
 await page.getByRole('button',{name:'Lưu đối tác'}).click();
 await page.getByText('Đối tác sửa '+tag,{exact:true}).waitFor();
 await page.getByRole('button',{name:'Xóa Q'+tag,exact:true}).click();
 await page.getByRole('button',{name:'Xóa Q'+tag,exact:true}).waitFor({state:'detached'});
}
console.log('Supplier/customer CRUD passed');

await page.goto(url+'/Warehouses/Edit');
await page.getByLabel('Mã kho',{exact:true}).fill('Q'+tag);
await page.getByLabel('Tên kho',{exact:true}).fill('Kho mới '+tag);
await page.getByRole('button',{name:'Lưu kho'}).click();
await page.getByRole('heading',{name:'Kho mới '+tag,exact:true}).waitFor();
const warehouseId=page.url().split('/').pop();
await page.getByLabel('Tên khu mới',{exact:true}).fill('Khu 1');
await page.getByRole('button',{name:'Thêm khu',exact:true}).click();
await page.getByLabel('Khu của kệ mới',{exact:true}).selectOption({label:'Khu 1'});
await page.getByLabel('Mã kệ mới',{exact:true}).fill('R1');
await page.getByRole('button',{name:'Thêm kệ',exact:true}).click();
await page.getByRole('link',{name:'Thêm ô',exact:true}).click();
await page.getByLabel('Mã ô',{exact:true}).fill('L1');
await page.getByLabel('Kệ',{exact:true}).selectOption({index:1});
await page.getByRole('button',{name:'Lưu vị trí'}).click();
await page.getByRole('link',{name:'Sửa L1',exact:true}).click();
const locationId=page.url().split('/').pop().split('?')[0];
await page.getByLabel('Mã ô',{exact:true}).fill('L2');
await page.getByRole('button',{name:'Lưu vị trí'}).click();
await page.getByRole('link',{name:'Sửa L2',exact:true}).waitFor();
await page.getByRole('button',{name:'Xóa L2',exact:true}).click();
await page.getByRole('button',{name:'Xóa kệ R1',exact:true}).click();
await page.getByRole('button',{name:'Xóa khu Khu 1',exact:true}).click();
await page.getByRole('button',{name:'Xóa kho',exact:true}).click();
await page.getByText('Q'+tag,{exact:true}).waitFor({state:'detached'});
console.log('Warehouse-area-shelf-location CRUD passed');
assert.deepEqual(errors,[]);
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});





