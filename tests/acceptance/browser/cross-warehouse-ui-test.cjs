
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 try{
 const page=await browser.newPage();
 await page.goto(url+'/Account/Login');
 await page.getByLabel('Tên đăng nhập',{exact:true}).fill('operator');
 await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
 await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
 await page.goto(url+'/Purchases/Create');
 const token=await page.locator('#main input[name="__RequestVerificationToken"]').inputValue();
 const warehouseId=process.env.QLK_TEST_WAREHOUSE_B;
 const before=await page.request.post(url+'/Purchases/Create',{form:{__RequestVerificationToken:token,Code:'CROSS-WAREHOUSE',WarehouseId:warehouseId,SupplierId:'1','Lines[0].ProductId':'1','Lines[0].Quantity':'1','Lines[0].UnitPrice':'1'}});
 assert.equal(before.status(),403);
 const warehouse=await page.request.post(url+'/Warehouses/Edit/'+warehouseId,{form:{__RequestVerificationToken:token,Code:'ILLEGAL',Name:'ILLEGAL',IsActive:'true'}});
 assert.equal(warehouse.status(),403);
 const read=await page.goto(url+'/Warehouses/Details/'+warehouseId);
 assert.equal(read.status(),403);
 console.log('AUTH-02 direct URL and POST cross-warehouse access rejected with 403');
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






