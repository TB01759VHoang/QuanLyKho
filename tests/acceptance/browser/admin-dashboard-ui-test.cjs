
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const {randomBytes}=require('node:crypto');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const adminContext=await browser.newContext({viewport:{width:1440,height:1050}});
const page=await adminContext.newPage();
page.setDefaultTimeout(10000);
const errors=[];
page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
await page.getByRole('heading',{name:'Tổng quan kho'}).waitFor();
await page.getByRole('heading',{name:'Chứng từ cần xử lý'}).waitFor();
await page.screenshot({path:'work/dashboard-desktop.png',fullPage:true});
await page.goto(url+'/Administration/Index');
await page.getByRole('link',{name:'Sửa admin',exact:true}).click();
await page.getByLabel('Tài khoản hoạt động',{exact:true}).uncheck();
await page.getByRole('button',{name:'Lưu tài khoản'}).click();
await page.getByText('Cần giữ ít nhất một tài khoản quản trị hoạt động.').waitFor();
await page.goto(url+'/Administration/Role');
const tag=Date.now().toString();
const role='QA Read '+tag;
const createdPassword=randomBytes(24).toString('base64');
await page.getByLabel('Tên vai trò',{exact:true}).fill(role);
await page.getByRole('checkbox',{name:'Xem danh mục',exact:true}).check();
await page.getByRole('checkbox',{name:'Xem kho, tồn và lịch sử',exact:true}).check();
await page.getByRole('button',{name:'Lưu vai trò'}).click();
await page.getByRole('link',{name:role,exact:true}).waitFor();
await page.goto(url+'/Administration/Account');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('reader-'+tag);
await page.getByLabel('Mật khẩu mới',{exact:true}).fill(createdPassword);
await page.getByLabel('Mã nhân viên',{exact:true}).fill('EMP'+tag);
await page.getByLabel('Họ tên',{exact:true}).fill('Nhân viên đọc '+tag);
await page.getByRole('checkbox',{name:role,exact:true}).check();
await page.getByRole('checkbox',{name:'QA-A · Kho thử A',exact:true}).check();
await page.getByRole('button',{name:'Lưu tài khoản'}).click();
const editLink=page.getByRole('link',{name:'Sửa reader-'+tag,exact:true});
await editLink.waitFor();
const editUrl=url+(await editLink.getAttribute('href'));

const userContext=await browser.newContext();
const reader=await userContext.newPage();
await reader.goto(url+'/Account/Login');
await reader.getByLabel('Tên đăng nhập',{exact:true}).fill('reader-'+tag);
await reader.getByLabel('Mật khẩu',{exact:true}).fill(createdPassword);
await reader.getByRole('button',{name:'Đăng nhập'}).click();
await reader.goto(url+'/Warehouses');
await reader.getByText('QA-A',{exact:true}).waitFor();
assert.equal(await reader.getByText('QA-B',{exact:true}).count(),0);
assert.equal((await reader.goto(url+'/Administration')).status(),403);
await page.goto(editUrl);
await page.getByRole('checkbox',{name:'QA-A · Kho thử A',exact:true}).uncheck();
await page.getByRole('button',{name:'Lưu tài khoản'}).click();
await reader.goto(url+'/Warehouses');
await reader.getByText('Chưa có kho được cấp quyền.').waitFor();
await page.goto(editUrl);
await page.getByLabel('Mật khẩu mới',{exact:true}).fill(randomBytes(24).toString('base64'));
await page.getByRole('button',{name:'Lưu tài khoản'}).click();
await reader.goto(url+'/Products');
assert.match(reader.url(),/Account\/Login/);
await userContext.close();
console.log('Admin roles/accounts/warehouse assignments passed; live permission refresh and password-reset session revocation passed; last admin protected');
for(const width of [390,768,1440]){
 await page.setViewportSize({width,height:1000});
 await page.goto(url+'/');
 assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>window.innerWidth+2),false);
 if(width<992){
   await page.getByRole('button',{name:'Mở menu',exact:true}).click();
   await page.getByRole('link',{name:'Sản phẩm',exact:true}).waitFor({state:'visible'});
   await page.getByRole('button',{name:'Đóng menu',exact:true}).click();
   await page.locator('#navigation').waitFor({state:'hidden'});
 }
 if(width===390)await page.screenshot({path:'work/dashboard-mobile.png',fullPage:true});
}
assert.deepEqual(errors,[]);
console.log('Dashboard and sidebar responsive checks passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});







