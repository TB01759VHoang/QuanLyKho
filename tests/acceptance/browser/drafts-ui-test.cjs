
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const context=await browser.newContext({viewport:{width:1440,height:1100}});
const page=await context.newPage();
page.setDefaultTimeout(10000);
const errors=[];
page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
page.on('dialog',dialog=>dialog.accept());
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
const tag=Date.now().toString();

await page.goto(url+'/Purchases/Create');
await page.getByLabel('Mã đơn',{exact:true}).fill('EDIT-PO-'+tag);
await page.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
await page.getByLabel('Kho nhận',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('12');
await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
await page.getByRole('button',{name:'Lưu đơn nháp'}).click();
await page.getByRole('link',{name:'Sửa đơn nháp',exact:true}).click();
const oldValues=await page.locator('#main form').evaluate(form=>Object.fromEntries(new FormData(form)));
const editUrl=page.url();
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('13');
await page.getByRole('button',{name:'Lưu đơn nháp'}).click();
await page.getByText('13.00',{exact:true}).first().waitFor();
const detailsAfterSave=page.url();
const stale=await page.request.post(editUrl,{form:oldValues});
assert.match(await stale.text(),/phi&#xEA;n kh&#xE1;c|Đơn đã được sửa|&#x110;&#x1A1;n|Đ&#x1A1;n/);
assert.equal(stale.status(),200);
await page.goto(detailsAfterSave);
assert.equal(await page.locator('tbody tr').first().locator('td').nth(1).innerText(),'13.00');
await page.getByRole('button',{name:'Duyệt đơn mua'}).click();
await page.getByRole('link',{name:'Lập phiếu nhập',exact:true}).click();
await page.getByLabel('Mã phiếu nhập',{exact:true}).fill('EDIT-IN-'+tag);
await page.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('3');
await page.getByRole('combobox',{name:'Vị trí dòng 1',exact:true}).selectOption({label:'QA-A1'});
await page.getByRole('button',{name:'Lưu phiếu chờ kiểm'}).click();
const importUrl=page.url();
await page.getByRole('spinbutton',{name:'Đạt dòng 1',exact:true}).fill('3');
await page.getByRole('button',{name:'Lưu biên bản kiểm'}).click();
await page.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
await page.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('4');
await page.getByRole('button',{name:'Lưu phiếu chờ kiểm'}).click();
await page.getByText('Chưa có biên bản kiểm hàng.').waitFor();
await page.getByRole('button',{name:'Xác nhận chốt nhập'}).click();
await page.getByText('Cần biên bản kiểm đạt đủ số lượng trên toàn bộ phiếu.').waitFor();
await page.getByRole('button',{name:'Hủy phiếu chưa chốt',exact:true}).click();
await page.locator('[data-status="CANCELLED"]').waitFor();

await page.goto(url+'/Sales/Create');
await page.getByLabel('Mã đơn bán',{exact:true}).fill('EDIT-SO-'+tag);
await page.getByLabel('Khách hàng',{exact:true}).selectOption({index:1});
await page.getByLabel('Kho xuất',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');
await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('150');
await page.getByRole('button',{name:'Lưu đơn bán nháp'}).click();
await page.getByRole('link',{name:'Sửa đơn nháp',exact:true}).click();
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('11');
await page.getByRole('button',{name:'Lưu đơn bán nháp'}).click();
await page.getByRole('button',{name:'Duyệt đơn bán'}).click();
await page.getByRole('link',{name:'Lập phiếu xuất',exact:true}).click();
await page.getByLabel('Mã phiếu xuất',{exact:true}).fill('EDIT-OUT-'+tag);
await page.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill('2');
await page.getByRole('combobox',{name:'Ô nguồn dòng 1',exact:true}).selectOption({index:1});
await page.getByRole('button',{name:'Lưu phiếu chờ chốt'}).click();
await page.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
await page.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill('1');
await page.getByRole('button',{name:'Lưu phiếu chờ chốt'}).click();
await page.getByRole('button',{name:'Hủy phiếu chưa chốt',exact:true}).click();
await page.locator('[data-status="CANCELLED"]').waitFor();
await page.goto(url+'/Purchases?search=EDIT-PO-'+tag+'&status=APPROVED');
assert.equal(await page.locator('tbody tr').count(),1);
await page.goto(url+'/Sales?search=EDIT-SO-'+tag+'&status=APPROVED');
assert.equal(await page.locator('tbody tr').count(),1);
assert.deepEqual(errors,[]);
console.log('Purchase/sales draft edit, stale update rejection, receipt edit clears inspection, receipt cancellation, list filters passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






