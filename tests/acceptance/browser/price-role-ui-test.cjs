
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const context=await browser.newContext({viewport:{width:1440,height:1050}});
const admin=await context.newPage();
await admin.goto(url+'/Account/Login');
await admin.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await admin.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await admin.getByRole('button',{name:'Đăng nhập'}).click();
const tag=Date.now().toString();
const createdPassword=require('node:crypto').randomBytes(24).toString('base64');
await admin.goto(url+'/Administration/Role');
await admin.getByLabel('Tên vai trò',{exact:true}).fill('Price scope '+tag);
for(const name of ['Xem danh mục','Xem kho, tồn và lịch sử','Xem mua và nhập','Xem bán và xuất','Lập đơn mua','Lập đơn bán']){
 await admin.getByRole('checkbox',{name,exact:true}).check();
}
await admin.getByRole('button',{name:'Lưu vai trò'}).click();
await admin.goto(url+'/Administration/Account');
await admin.getByLabel('Tên đăng nhập',{exact:true}).fill('noprice-'+tag);
await admin.getByLabel('Mật khẩu mới',{exact:true}).fill(createdPassword);
await admin.getByLabel('Mã nhân viên',{exact:true}).fill('NP'+tag);
await admin.getByLabel('Họ tên',{exact:true}).fill('Nhân viên không xem giá');
await admin.getByRole('checkbox',{name:'Price scope '+tag,exact:true}).check();
await admin.getByRole('checkbox',{name:'QA-A · Kho thử A',exact:true}).check();
await admin.getByRole('button',{name:'Lưu tài khoản'}).click();
await admin.goto(url+'/Purchases');
const purchaseLink=await admin.locator('tbody a').first().getAttribute('href');
await admin.goto(url+'/Sales');
const salesLink=await admin.locator('tbody a').first().getAttribute('href');
const userContext=await browser.newContext();
const reader=await userContext.newPage();
await reader.goto(url+'/Account/Login');
await reader.getByLabel('Tên đăng nhập',{exact:true}).fill('noprice-'+tag);
await reader.getByLabel('Mật khẩu',{exact:true}).fill(createdPassword);
await reader.getByRole('button',{name:'Đăng nhập'}).click();
for(const path of [purchaseLink,salesLink]){
 const response=await reader.goto(url+path);
 assert.equal(response.status(),200);
 assert.equal(await reader.getByRole('columnheader',{name:'Đơn giá',exact:true}).count(),0);
}
for(const path of ['/Purchases/Create','/Sales/Create']){
 assert.equal((await reader.goto(url+path)).status(),403);
}
console.log('Per-role prices hidden and price-entry endpoints forbidden without PRICES_VIEW');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






