
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const fs=require('node:fs');
const url='http://127.0.0.1:51863';
(async()=>{
const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
try{
const page=await browser.newPage({viewport:{width:1440,height:1000}});
page.setDefaultTimeout(12000);
const errors=[];
page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
await page.goto(url+'/Account/Login');
await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
const tag=Date.now().toString();
await page.goto(url+'/Partners/Edit?kind=customers');
await page.getByLabel('Mã đối tác',{exact:true}).fill('C'+tag);
await page.getByLabel('Tên đối tác',{exact:true}).fill('Khách QA '+tag);
await page.getByRole('button',{name:'Lưu đối tác'}).click();
await page.goto(url+'/Sales/Create');
await page.getByLabel('Mã đơn bán',{exact:true}).fill('QA-SO-'+tag);
await page.getByLabel('Khách hàng',{exact:true}).selectOption({label:'C'+tag+' · Khách QA '+tag});
await page.getByLabel('Kho xuất',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:'QA-PROD · Hàng kiểm thử'});
await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');
await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('150');
await page.getByRole('button',{name:'Lưu đơn bán nháp'}).click();
await page.getByRole('heading',{name:'QA-SO-'+tag,exact:true}).waitFor();
const orderUrl=page.url();
await page.getByRole('button',{name:'Duyệt đơn bán'}).click();
const exports=[];
for(const [index,quantity] of [3,2].entries()){
 await page.getByRole('link',{name:'Lập phiếu xuất',exact:true}).click();
 await page.getByLabel('Mã phiếu xuất',{exact:true}).fill('QA-OUT-'+tag+'-'+index);
 await page.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill(String(quantity));
 const source=page.getByRole('combobox',{name:'Ô nguồn dòng 1',exact:true});
 await source.selectOption({index:1});
 await page.getByRole('button',{name:'Lưu phiếu chờ chốt'}).click();
 await page.getByRole('heading',{name:'QA-OUT-'+tag+'-'+index,exact:true}).waitFor();
 exports.push(page.url());
 const postForm=page.locator('form').filter({has:page.getByRole('button',{name:'Xác nhận chốt xuất'})});
 const formData=await postForm.evaluate(form=>Object.fromEntries(new FormData(form)));
 const postAction=await postForm.getAttribute('action');
 await page.getByRole('button',{name:'Xác nhận chốt xuất'}).click();
 await page.getByText('Phiếu xuất đã được ghi sổ.').waitFor();
 assert.equal((await page.request.post(url+postAction,{form:formData})).status(),200);
 if(index===0){
  await page.getByRole('link',{name:'Lập đợt giao',exact:true}).click();
  await page.locator('#Method').selectOption('CARRIER');
  await page.locator('#Carrier').fill('Vận chuyển QA');
  await page.locator('#Phone').fill('0900000011');
  await page.locator('#Planned').fill(new Date(Date.now()+172800000).toISOString().slice(0,16));
  await page.getByLabel('Địa chỉ giao',{exact:true}).fill('Địa chỉ kiểm thử');
  await page.getByRole('spinbutton',{name:'Số giao dòng 1',exact:true}).fill('4');
  await page.getByRole('button',{name:'Xác nhận đợt giao'}).click();
  await page.getByText('Tối đa 3.',{exact:true}).waitFor();
  await page.getByRole('spinbutton',{name:'Số giao dòng 1',exact:true}).fill('3');
  await page.getByRole('button',{name:'Xác nhận đợt giao'}).click();
  await page.getByRole('button',{name:/^Xác nhận bàn giao GH-/}).click();
  await page.getByLabel('Người nhận hoặc số biên bản').fill('Biên nhận QA');
  await page.getByRole('button',{name:/^Đã giao GH-/}).click();
  await page.locator('[data-status="DELIVERED"]').waitFor();
 }
 await page.goto(orderUrl);
}
const cells=await page.locator('tbody tr').first().locator('td').allTextContents();
assert.equal(cells[3],'5.00');
assert.equal(cells[4],'5.00');
assert.equal(cells[5],'3.00');
await page.screenshot({path:'work/sales-completed.png'});
fs.writeFileSync('work/sales-ui-result.json',JSON.stringify({orderUrl,exports}));
assert.deepEqual(errors,[]);
console.log('OUT-01 passed; DELIVERY-01 excess rejected and delivery complete; TX-01 export retry passed');
}finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});





