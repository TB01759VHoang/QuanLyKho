
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const page=await browser.newPage();
const errors=[];
page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('operator');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
await page.goto(url+'/Inventory?search=QA-PROD');
await page.getByText('QA-PROD',{exact:true}).waitFor();
await page.getByText('QA-A',{exact:true}).waitFor();
await page.getByRole('link',{name:'Xem lịch sử biến động'}).click();
await page.getByText('IMPORT',{exact:true}).first().waitFor();
assert.equal((await page.goto(url+'/Inventory?warehouseId='+process.env.QLK_TEST_WAREHOUSE_B)).status(),403);
assert.equal((await page.goto(url+'/Inventory/History?warehouseId='+process.env.QLK_TEST_WAREHOUSE_B)).status(),403);
await page.getByRole('button',{name:'Đăng xuất'}).click();
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
for(const width of [390,768,1440]){
 await page.setViewportSize({width,height:1000});
 for(const path of ['/Inventory?search=QA-PROD','/Inventory/History','/Purchases/Create']){
  assert.equal((await page.goto(url+path)).status(),200);
  assert.ok(await page.locator('#main h1').count()>0);
  const overflow=await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth+2);
  assert.equal(overflow,false,'Page overflow at '+width+' '+path);
 }
 if(width===390) await page.screenshot({path:'work/purchase-mobile.png',fullPage:true});
}
assert.deepEqual(errors,[]);
console.log('Inventory and history read from SQL passed; cross-warehouse filters forbidden; UI sizes 390/768/1440 passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






