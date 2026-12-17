
const { chromium }=require(process.argv[2]);
const assert=require('node:assert/strict');
const {writeFileSync}=require('node:fs');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true,args:['--no-first-run']});
try{
const page=await browser.newPage({viewport:{width:1440,height:1000}});
const errors=[];
page.on('pageerror',e=>errors.push(e.message));
page.on('response',r=>{if(r.status()>=500) errors.push(r.url()+' '+r.status());});
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
await page.getByRole('heading',{name:'Tổng quan kho'}).waitFor();
await page.getByRole('navigation',{name:'Điều hướng chính'}).getByRole('link',{name:'Đơn mua',exact:true}).click();
await page.getByRole('link',{name:'Lập đơn mua',exact:true}).click();
const suffix=Date.now().toString();
await page.getByLabel('Mã đơn',{exact:true}).fill('QA-PO-'+suffix);
await page.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
await page.getByLabel('Kho nhận',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
await page.getByRole('combobox',{name:'Sản phẩm dòng 1'}).selectOption({label:'QA-PROD · Hàng kiểm thử'});
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('12');
await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
await page.getByRole('button',{name:'Lưu đơn nháp'}).click();
await page.getByRole('heading',{name:'QA-PO-'+suffix,exact:true}).waitFor();
const orderId=page.url().split('/').pop();
await page.getByRole('button',{name:'Duyệt đơn mua'}).click();
await page.getByRole('link',{name:'Lập phiếu nhập',exact:true}).click();
await page.getByLabel('Mã phiếu nhập',{exact:true}).fill('QA-IN-'+suffix);
await page.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('12');
await page.getByRole('combobox',{name:'Vị trí dòng 1',exact:true}).selectOption({label:'QA-A1'});
await page.getByRole('button',{name:'Lưu phiếu chờ kiểm'}).click();
await page.getByRole('heading',{name:'QA-IN-'+suffix,exact:true}).waitFor();
const receiptId=page.url().split('/').pop();
await page.getByRole('button',{name:'Xác nhận chốt nhập'}).click();
await page.getByText('Cần biên bản kiểm đạt đủ số lượng trên toàn bộ phiếu.').waitFor();
await page.getByRole('spinbutton',{name:'Đạt dòng 1',exact:true}).fill('12');
await page.getByRole('button',{name:'Lưu biên bản kiểm'}).click();
await page.getByText('Đã lưu biên bản kiểm hàng.').waitFor();
await page.getByRole('button',{name:'Xác nhận chốt nhập'}).click();
await page.getByText('Phiếu nhập đã được ghi sổ.').waitFor();
await page.locator('[data-status="COMPLETED"]').waitFor();
await page.getByRole('link',{name:'Về đơn mua'}).click();
assert.equal(await page.locator('tbody tr').first().locator('td').nth(3).innerText(),'12.00');
await page.screenshot({path:'work/purchase-completed.png'});
writeFileSync('work/purchase-ui-result.json',JSON.stringify({orderId,receiptId}));
assert.deepEqual(errors,[]);
console.log('IN-01 UI passed; IN-02 missing inspection rejected; purchase progress verified');
} finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






