
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const context=await browser.newContext();
const page=await context.newPage();
page.setDefaultTimeout(10000);
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
await page.goto(url+'/Transfers/Create');
const aId=await page.locator('#from option').filter({hasText:'QA-A · Kho thử A'}).getAttribute('value');
const bId=process.env.QLK_TEST_WAREHOUSE_B;
const tag=Date.now().toString();
await page.goto(url+'/Counts/Create?warehouseId='+aId);
const countForm=page.locator('form[method="post"]').filter({has:page.getByRole('button',{name:'Lưu phiên kiểm kê'})});
const forged=await countForm.evaluate(form=>Object.fromEntries(new FormData(form)));
forged.Snapshot=forged.Snapshot.slice(0,-6)+'FORGED';
forged.Code='BAD-'+tag;
assert.equal((await page.request.post(url+'/Counts/Create',{form:forged})).status(),400);

await page.getByLabel('Mã kiểm kê',{exact:true}).fill('STALE-'+tag);
for(const row of await page.locator('tbody tr').all()){
 const quantity=Number(await row.locator('td').nth(2).innerText());
 const target=(await row.locator('td').first().innerText()).includes('QA-PROD');
 await row.getByRole('spinbutton').fill(String(quantity+(target?1:0)));
}
await page.getByRole('button',{name:'Lưu phiên kiểm kê'}).click();
await page.getByLabel('Lý do duyệt',{exact:true}).fill('Stale quantity fixture');
await page.getByRole('button',{name:'Duyệt kiểm kê'}).click();
await page.getByRole('button',{name:'Xác nhận chốt kiểm kê'}).waitFor();
const countUrl=page.url();
const second=await context.newPage();
await second.goto(url+'/Transfers/Create?fromWarehouseId='+aId+'&toWarehouseId='+bId);
await second.getByLabel('Mã chuyển kho',{exact:true}).fill('STALEMOVE-'+tag);
const sku=second.getByRole('combobox',{name:'SKU nguồn dòng 1',exact:true});
await sku.selectOption(await sku.locator('option').filter({hasText:'QA-PROD / QA-A1'}).getAttribute('value'));
await second.getByRole('combobox',{name:'Ô đích dòng 1',exact:true}).selectOption({label:'QA-B1'});
await second.getByRole('spinbutton',{name:'Số chuyển dòng 1',exact:true}).fill('1');
await second.getByRole('button',{name:'Lưu phiếu chuyển'}).click();
await second.getByRole('button',{name:'Xác nhận xuất kho nguồn'}).click();
await second.getByText('Đã xác nhận xuất kho nguồn.').waitFor();
await page.getByRole('button',{name:'Xác nhận chốt kiểm kê'}).click();
await page.getByText('Kết quả kiểm kê hoặc tồn lúc chụp không còn khớp.').waitFor();
assert.equal(await page.locator('[data-status="CLOSED"]').count(),0);
console.log('COUNT-01 stale stock after approval rejected; protected snapshot tamper rejected');
await page.goto(url+'/Inventory/History?search=E2E-');
assert.ok(await page.getByRole('link',{name:/Kiểm kê \d+/}).count()>0);
await page.getByRole('link',{name:/Kiểm kê \d+/}).first().click();
await page.getByRole('heading',{name:/E-COUNT-/}).waitFor();
console.log('Ledger document trace to count passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});






