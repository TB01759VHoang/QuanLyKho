
const {chromium}=require(process.argv[2]);
const fs=require('node:fs');
const assert=require('node:assert/strict');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const page=await browser.newPage({viewport:{width:1440,height:1100}});
page.setDefaultTimeout(10000);
page.on('dialog',d=>d.accept());
const errors=[];
page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
const source=JSON.parse(fs.readFileSync('work/stage4-ui-result.json','utf8'));
const tag=Date.now().toString();
await page.goto(url+'/Transfers/Create');
const aId=await page.locator('#from option').filter({hasText:'QA-A · Kho thử A'}).getAttribute('value');
await page.goto(url+'/Transfers/Create?fromWarehouseId='+aId+'&toWarehouseId='+process.env.QLK_TEST_WAREHOUSE_B);
await page.getByLabel('Mã chuyển kho',{exact:true}).fill('EDIT-MOVE-'+tag);
const sku=page.getByRole('combobox',{name:'SKU nguồn dòng 1',exact:true});
await sku.selectOption(await sku.locator('option').filter({hasText:'QA-PROD / QA-A1'}).getAttribute('value'));
await page.getByRole('combobox',{name:'Ô đích dòng 1',exact:true}).selectOption({label:'QA-B1'});
await page.getByRole('spinbutton',{name:'Số chuyển dòng 1',exact:true}).fill('1');
await page.getByRole('button',{name:'Lưu phiếu chuyển'}).click();
await page.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
await page.getByRole('spinbutton',{name:'Số chuyển dòng 1',exact:true}).fill('2');
await page.getByRole('button',{name:'Lưu phiếu chuyển'}).click();
await page.getByRole('button',{name:'Hủy phiếu chưa chốt',exact:true}).click();
await page.locator('[data-status="CANCELLED"]').waitFor();
for(const kind of ['customer','supplier']){
 const id=kind==='customer'?source.exportId:source.importId;
 await page.goto(url+'/Returns/Create?kind='+kind+'&sourceId='+id);
 await page.getByLabel('Mã phiếu trả',{exact:true}).fill('EDIT-RET-'+tag+kind[0]);
 await page.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('1');
 await page.getByRole('combobox',{name:'Ô trả dòng 1',exact:true}).selectOption({label:'QA-A1'});
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 await page.getByRole('link',{name:'Sửa phiếu chưa chốt',exact:true}).click();
 await page.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('2');
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 assert.equal(await page.locator('tbody tr').first().locator('td').nth(2).innerText(),'2.00');
 await page.getByRole('button',{name:'Hủy phiếu chưa chốt',exact:true}).click();
 await page.locator('[data-status="CANCELLED"]').waitFor();
}
assert.deepEqual(errors,[]);
console.log('Transfer, customer return and supplier return drafts edit/cancel passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});





