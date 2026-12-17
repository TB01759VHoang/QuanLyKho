
const { chromium } = require(process.argv[2]);
const assert = require('node:assert/strict');
const url = 'http://127.0.0.1:51863';
(async () => {
 const browser = await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', headless:true, args:['--no-first-run']});
 try {
  const page = await browser.newPage({viewport:{width:1440,height:900}});
  const errors=[];
  page.on('pageerror', e=>errors.push(e.message));
  assert.equal((await page.goto(url+'/')).status(),200);
  assert.match(page.url(),/Account\/Login/);
  assert.equal((await page.request.get(url+'/css/site.css')).status(),200);
  assert.equal((await page.request.get(url+'/not-a-route')).status(),404);
  console.log('BASE-02 passed');
  assert.equal((await page.request.post(url+'/Account/Login',{form:{UserName:'operator',Password:process.env.QLK_TEST_PASSWORD}})).status(),400);
  console.log('AUTH-03 passed');
  const signIn = async password => {
   await page.getByLabel('Tên đăng nhập',{exact:true}).fill('operator');
   await page.getByLabel('Mật khẩu',{exact:true}).fill(password);
   await page.getByRole('button',{name:'Đăng nhập'}).click();
  };
  await signIn('wrong-password');
  await page.getByText('Tên đăng nhập hoặc mật khẩu không hợp lệ.').waitFor();
  await signIn(process.env.QLK_TEST_PASSWORD);
  await page.getByRole('heading',{name:'Tổng quan kho'}).waitFor();
  await page.getByRole('link',{name:'Sản phẩm',exact:true}).click();
  await page.getByText('QA-PROD',{exact:true}).waitFor();
  await page.getByLabel('Mã hoặc tên sản phẩm').fill('no-matching-product');
  await page.getByRole('button',{name:'Tìm kiếm'}).click();
  await page.getByText('Không tìm thấy sản phẩm phù hợp.').waitFor();
  await page.getByRole('link',{name:'Kho hàng',exact:true}).click();
  await page.getByText('QA-A',{exact:true}).waitFor();
  assert.equal(await page.getByText('QA-B',{exact:true}).count(),0);
  await page.getByRole('link',{name:'Xem chi tiết QA-A'}).click();
  await page.getByRole('heading',{name:'Kho thử A'}).waitFor();
  assert.equal((await page.goto(url+'/Warehouses/Details/'+process.env.QLK_TEST_WAREHOUSE_B)).status(),403);
  await page.getByRole('heading',{name:'Không có quyền truy cập'}).waitFor();
  console.log('AUTH-02 reads passed');
  await page.getByRole('button',{name:'Đăng xuất'}).click();
  assert.match(page.url(),/Account\/Login/);
  await page.goto(url+'/Products');
  assert.match(page.url(),/Account\/Login/);
  assert.deepEqual(errors,[]);
  console.log('AUTH-01 passed; product listing and search passed');
 } finally {
  await browser.close();
 }
})().catch(error=>{console.error(error);process.exitCode=1});






