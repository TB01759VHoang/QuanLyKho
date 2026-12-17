
const {chromium}=require(process.argv[2]);
const assert=require('node:assert/strict');
const fs=require('node:fs');
const url='http://127.0.0.1:51863';
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.QLK_EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 try{
 const page=await browser.newPage({viewport:{width:1440,height:1050}});
 page.setDefaultTimeout(12000);
 const errors=[];
 page.on('pageerror',e=>errors.push(e.message));
 page.on('response',r=>{if(r.status()>=500)errors.push(r.url());});
 await page.goto(url+'/Account/Login');
 await page.getByLabel('Tên đăng nhập',{exact:true}).fill('admin');
 await page.getByLabel('Mật khẩu',{exact:true}).fill(process.env.QLK_TEST_PASSWORD);
 await page.getByRole('button',{name:'Đăng nhập'}).click();
await page.getByRole('heading',{name:'Tổng quan kho',exact:true}).waitFor();
 const tag=Date.now().toString();
 const code='E2E-'+tag;
 await page.goto(url+'/Products/Edit');
 await page.getByLabel('Mã SKU',{exact:true}).fill(code);
 await page.getByLabel('Tên sản phẩm',{exact:true}).fill('Hàng đối soát '+tag);
 await page.getByLabel('Danh mục',{exact:true}).selectOption({index:1});
 await page.getByLabel('Đơn vị cơ sở',{exact:true}).selectOption({index:1});
 await page.getByLabel('Giá niêm yết',{exact:true}).fill('200000');
 await page.getByRole('button',{name:'Lưu sản phẩm'}).click();
 await page.goto(url+'/Partners/Edit?kind=customers');
 await page.getByLabel('Mã đối tác',{exact:true}).fill('E'+tag);
 await page.getByLabel('Tên đối tác',{exact:true}).fill('Khách đối soát '+tag);
 await page.getByRole('button',{name:'Lưu đối tác'}).click();

 await page.goto(url+'/Purchases/Create');
 await page.getByLabel('Mã đơn',{exact:true}).fill('E-PO-'+tag);
 await page.getByLabel('Nhà cung cấp',{exact:true}).selectOption({label:'QA-SUP · QA Supplier'});
 await page.getByLabel('Kho nhận',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
 const aId=await page.getByLabel('Kho nhận',{exact:true}).inputValue();
 await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:code+' · Hàng đối soát '+tag});
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('12');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('100');
 await page.getByRole('button',{name:'Lưu đơn nháp'}).click();
 await page.getByRole('button',{name:'Duyệt đơn mua'}).click();
 await page.getByRole('link',{name:'Lập phiếu nhập',exact:true}).click();
 await page.getByLabel('Mã phiếu nhập',{exact:true}).fill('E-IN-'+tag);
 await page.getByRole('spinbutton',{name:'Số nhận dòng 1',exact:true}).fill('12');
 await page.getByRole('combobox',{name:'Vị trí dòng 1',exact:true}).selectOption({label:'QA-A1'});
 await page.getByRole('button',{name:'Lưu phiếu chờ kiểm'}).click();
 const importUrl=page.url();
 const importId=importUrl.match(/\/(\d+)(?:\?|$)/)[1];
 await page.getByRole('spinbutton',{name:'Đạt dòng 1',exact:true}).fill('12');
 await page.getByRole('button',{name:'Lưu biên bản kiểm'}).click();
 await page.getByRole('button',{name:'Xác nhận chốt nhập'}).click();
 await page.getByText('Phiếu nhập đã được ghi sổ.').waitFor();

 await page.goto(url+'/Sales/Create');
 await page.getByLabel('Mã đơn bán',{exact:true}).fill('E-SO-'+tag);
 await page.getByLabel('Khách hàng',{exact:true}).selectOption({label:'E'+tag+' · Khách đối soát '+tag});
 await page.getByLabel('Kho xuất',{exact:true}).selectOption({label:'QA-A · Kho thử A'});
 await page.getByRole('combobox',{name:'Sản phẩm dòng 1',exact:true}).selectOption({label:code+' · Hàng đối soát '+tag});
 await page.getByRole('spinbutton',{name:'Số lượng dòng 1',exact:true}).fill('10');
 await page.getByRole('spinbutton',{name:'Đơn giá dòng 1',exact:true}).fill('150');
 await page.getByRole('button',{name:'Lưu đơn bán nháp'}).click();
 await page.getByRole('button',{name:'Duyệt đơn bán'}).click();
 await page.getByRole('link',{name:'Lập phiếu xuất',exact:true}).click();
 await page.getByLabel('Mã phiếu xuất',{exact:true}).fill('E-OUT-'+tag);
 await page.getByRole('spinbutton',{name:'Số xuất dòng 1',exact:true}).fill('3');
 await page.getByRole('combobox',{name:'Ô nguồn dòng 1',exact:true}).selectOption({index:1});
 await page.getByRole('button',{name:'Lưu phiếu chờ chốt'}).click();
 const exportUrl=page.url();
 const exportId=exportUrl.match(/\/(\d+)(?:\?|$)/)[1];
 await page.getByRole('button',{name:'Xác nhận chốt xuất'}).click();
 await page.getByRole('link',{name:'Lập đợt giao',exact:true}).click();
 await page.locator('#Method').selectOption('CARRIER');
  await page.locator('#Carrier').fill('Vận chuyển QA');
  await page.locator('#Phone').fill('0900000011');
  await page.locator('#Planned').fill(new Date(Date.now()+172800000).toISOString().slice(0,16));
 await page.getByLabel('Địa chỉ giao',{exact:true}).fill('Địa chỉ kiểm thử');
 await page.getByRole('spinbutton',{name:'Số giao dòng 1',exact:true}).fill('3');
 await page.getByRole('button',{name:'Xác nhận đợt giao'}).click();
 await page.getByRole('button',{name:/^Xác nhận bàn giao GH-/}).click();
  await page.getByLabel('Người nhận hoặc số biên bản').fill('Biên nhận QA');
  await page.getByRole('button',{name:/^Đã giao GH-/}).click();
 console.log('E2E-01 purchase/import/export/delivery passed');

 await page.goto(url+'/Returns/Create?kind=customer&sourceId='+exportId);
 await page.getByLabel('Mã phiếu trả',{exact:true}).fill('E-RET-'+tag);
 await page.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('4');
 await page.getByRole('combobox',{name:'Ô trả dòng 1',exact:true}).selectOption({label:'QA-A1'});
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 await page.getByText('Chọn đúng dòng gốc, số lượng trong phần còn được trả và vị trí cùng kho. Hàng hỏng cần ô cách ly.').waitFor();
 await page.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('1');
 await page.getByRole('combobox',{name:'Tình trạng dòng 1',exact:true}).selectOption('DAMAGED');
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 await page.getByText('Chọn đúng dòng gốc, số lượng trong phần còn được trả và vị trí cùng kho. Hàng hỏng cần ô cách ly.').waitFor();
 await page.getByRole('combobox',{name:'Tình trạng dòng 1',exact:true}).selectOption('GOOD');
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 await page.getByRole('button',{name:'Xác nhận chốt trả'}).click();
 await page.getByText('Phiếu trả đã được ghi sổ.').waitFor();
 console.log('RETURN-01 good return posted; excess and wrong damaged location rejected');

 await page.goto(url+'/Transfers/Create?fromWarehouseId='+aId+'&toWarehouseId='+process.env.QLK_TEST_WAREHOUSE_B);
 await page.getByLabel('Mã chuyển kho',{exact:true}).fill('E-MOVE-'+tag);
 const source=page.getByRole('combobox',{name:'SKU nguồn dòng 1',exact:true});
 const sourceValue=await source.locator('option').filter({hasText:code+' / QA-A1'}).getAttribute('value');
 await source.selectOption(sourceValue);
 await page.getByRole('combobox',{name:'Ô đích dòng 1',exact:true}).selectOption({label:'QA-B1'});
 await page.getByRole('spinbutton',{name:'Số chuyển dòng 1',exact:true}).fill('2');
 await page.getByRole('button',{name:'Lưu phiếu chuyển'}).click();
 await page.getByRole('button',{name:'Xác nhận xuất kho nguồn'}).click();
 await page.getByLabel('Số nhận dòng 1',{exact:true}).fill('2');
 await page.getByRole('button',{name:'Ghi nhận đợt nhận'}).click();
 await page.getByText('Đã ghi nhận đợt nhận chuyển kho.').waitFor();
 console.log('TRANSFER-01 transfer posted');

 await page.goto(url+'/Returns/Create?kind=supplier&sourceId='+importId);
 await page.getByLabel('Mã phiếu trả',{exact:true}).fill('E-SUPRET-'+tag);
 await page.getByRole('spinbutton',{name:'Số trả dòng 1',exact:true}).fill('1');
 await page.getByRole('combobox',{name:'Ô trả dòng 1',exact:true}).selectOption({label:'QA-A1'});
 await page.getByRole('button',{name:'Lưu phiếu trả'}).click();
 await page.getByRole('button',{name:'Xác nhận chốt trả'}).click();
 await page.getByText('Phiếu trả đã được ghi sổ.').waitFor();
 console.log('RETURN-02 supplier return posted');

 await page.goto(url+'/Counts/Create?warehouseId='+aId);
 await page.getByLabel('Mã kiểm kê',{exact:true}).fill('E-COUNT-'+tag);
 const countRows=await page.locator('tbody tr').all();
 for(const row of countRows){
  const system=Number(await row.locator('td').nth(2).innerText());
  const isTarget=(await row.locator('td').first().innerText()).includes(code);
  if(isTarget)assert.equal(system,7);
  await row.getByRole('spinbutton').fill(String(system+(isTarget?3:0)));
 }
 await page.getByRole('button',{name:'Lưu phiên kiểm kê'}).click();
 await page.getByLabel('Lý do duyệt',{exact:true}).fill('Đối soát kiểm thử tăng 3');
 await page.getByRole('button',{name:'Duyệt kiểm kê'}).click();
 await page.getByRole('button',{name:'Xác nhận chốt kiểm kê'}).click();
 await page.getByText('Đã ghi sổ chênh lệch và đóng kiểm kê.').waitFor();
 await page.locator('[data-status="CLOSED"]').waitFor();
 console.log('COUNT-01 approved variance +3 posted');

 await page.goto(url+'/Inventory?search='+code);
 const stocks=await page.locator('tbody tr').all();
 assert.equal(stocks.length,2);
 for(const row of stocks){
  const cells=await row.locator('td').allTextContents();
  const expected=cells[0]==='QA-A'?'10.00':'2.00';
  assert.equal(cells[4],expected);
 }
 await page.screenshot({path:'work/canonical-inventory.png',fullPage:true});
 await page.getByRole('link',{name:'Xem lịch sử biến động'}).click();
 assert.equal(await page.locator('tbody tr').count(),7);
 assert.deepEqual(errors,[]);
 fs.writeFileSync('work/stage4-ui-result.json',JSON.stringify({code,importId,exportId}));
 console.log('E2E-01/LEDGER-01 browser canonical closing A=10/B=2; 7 ledger legs');
 }finally{await browser.close();}
})().catch(e=>{console.error(e);process.exitCode=1});





