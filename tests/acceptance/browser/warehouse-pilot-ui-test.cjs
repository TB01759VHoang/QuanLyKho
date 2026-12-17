const { chromium } = require(process.argv[2]);
const assert = require("node:assert/strict");
const { execFileSync } = require("node:child_process");
const { writeFileSync } = require("node:fs");
const root = process.env.QLK_SALES_TEST_URL;
const database = process.env.QLK_SALES_TEST_DATABASE;
const server = process.env.QLK_SALES_TEST_SERVER || "lpc:.\\SQLEXPRESS";
if (!root || !/^QuanLyKho_Integration_SalesB_[A-Za-z0-9_]+$/.test(database || "")) throw new Error("Use an isolated SalesB test database.");

function sql(query) {
    return execFileSync("sqlcmd", ["-S", server, "-E", "-C", "-b", "-W", "-h", "-1", "-d", database, "-Q",
        "SET NOCOUNT ON; " + query], { encoding: "utf8" }).trim();
}
(async () => {
    const browser = await chromium.launch({
        executablePath: "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", headless: true
    });
    const tests = [];
    const mark = (id, label) => { tests.push({id,label,status:"PASS"}); console.log(id + " " + label); };
    try {
        const goto = (page,path) => page.goto(root + path);
        const field = (page,name) => page.getByLabel(name,{exact:true});
        const btn = (page,name) => page.getByRole("button",{name,exact:true});
        const link = (page,name) => page.getByRole("link",{name,exact:true});
        const text = (page,value) => page.getByText(value,{exact:false}).first().waitFor();
        const state = (page,status) => page.locator("main [data-status=" + status + "]").first().waitFor();
        async function login(name) {
            const page=await browser.newPage({viewport:{width:1440,height:1000}});
            page.setDefaultTimeout(12000);
            await goto(page,"/Account/Login");
            await field(page,"Tên đăng nhập").fill(name);
            await field(page,"Mật khẩu").fill(process.env.QLK_TEST_PASSWORD);
            await btn(page,"Đăng nhập").click();
            await page.locator(".account-summary strong").getByText(name,{exact:true}).waitFor();
            return page;
        }
        const [admin,manager,operator,sales] = await Promise.all(["admin","manager","operator","sales"].map(login));
        const a=sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'");
        const b=sql("SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B'");
        const location=sql("SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'");
        assert.equal((await goto(sales,"/Operations")).status(),403);
        async function settings(id,mode,recount) {
            await goto(admin,"/Operations");
            const form=admin.locator("form").filter({has:admin.locator("#reservation-"+id)});
            await form.locator("select[name=mode]").selectOption(String(mode));
            await form.locator("input[name=recountEnabled]").setChecked(recount);
            await form.getByRole("button",{name:"Lưu cài đặt"}).click();
            await text(admin,"Đã lưu cài đặt kho.");
        }
        await settings(b,0,false);
        await settings(a,1,true);
        assert.equal(sql("SELECT STRING_AGG(CONVERT(varchar,ReservationMode),',') WITHIN GROUP(ORDER BY WarehouseId) FROM dbo.WarehouseOperations WHERE WarehouseId IN ("+a+","+b+")"),"1,0");
        mark("T03","Giữ tồn và kiểm đếm được cấu hình theo kho.");

        const productName="Phieu thu thuc te "+Date.now();
        await goto(admin,"/Products/Edit");
        await field(admin,"Tên sản phẩm").fill(productName);
        await field(admin,"Nguồn hàng").selectOption("DOMESTIC");
        await field(admin,"Danh mục").selectOption({index:1});
        await field(admin,"Đơn vị cơ sở").selectOption({index:1});
        await field(admin,"Giá niêm yết").fill("100000");
        await btn(admin,"Lưu sản phẩm").click();
        const code=new URL(admin.url()).searchParams.get("search");
        assert.match(code,/^SP-\d+$/);
        const product=sql("SELECT ProductId FROM dbo.Products WHERE ProductCode='"+code+"'");

        await goto(manager,"/Purchases/Create");
        await field(manager,"Nhà cung cấp").selectOption({index:1});
        await field(manager,"Kho nhận").selectOption(a);
        await field(manager,"Sản phẩm dòng 1").selectOption(product);
        await field(manager,"Số lượng dòng 1").fill("100");
        await field(manager,"Đơn giá dòng 1").fill("20000");
        await btn(manager,"Lưu đơn nháp").click();
        await btn(manager,"Duyệt đơn mua").click();
        await link(manager,"Lập phiếu nhập").click();
        await field(manager,"Số nhận dòng 1").fill("100");
        await field(manager,"Vị trí dòng 1").selectOption(location);
        await btn(manager,"Lưu phiếu chờ kiểm").click();
        await btn(manager,"Điền tất cả đạt").click();
        await btn(manager,"Lưu biên bản kiểm").click();
        await btn(manager,"Xác nhận chốt nhập").click();
        await state(manager,"COMPLETED");

        async function draft(qty) {
            await goto(sales,"/Sales/Create");
            await field(sales,"Khách hàng").selectOption({index:1});
            await field(sales,"Kho xuất").selectOption(a);
            await field(sales,"Sản phẩm dòng 1").selectOption(product);
            await field(sales,"Số lượng dòng 1").fill(String(qty));
            await btn(sales,"Lưu đơn bán nháp").click();
            return new URL(sales.url()).pathname;
        }
        const ordered=await draft(97);
        await goto(manager,ordered);
        await btn(manager,"Duyệt đơn bán").click();
        await state(manager,"APPROVED");
        assert.equal(sql("SELECT Available FROM dbo.SalesAvailability WHERE WarehouseId="+a+" AND ProductId="+product),"3.00");

        async function createCount(page, qty) {
            await goto(page,"/Counts/Create?warehouseId="+a);
            for(const row of await page.locator("tbody tr").all()){
                const actual=Number(await row.locator("td").nth(2).innerText());
                const item=await row.locator("td").first().innerText();
                await row.getByRole("spinbutton").fill(String(item.includes(code)?qty:actual));
            }
            await btn(page,"Lưu phiên kiểm kê").click();
            return new URL(page.url()).pathname;
        }
        const check=await createCount(operator,96);
        await text(operator,"thiếu 1");
        await goto(manager,check);
        await btn(manager,"Nhận xử lý").click();
        await text(manager,"Đã lưu xử lý chênh lệch.");
        await field(manager,"Kết quả xử lý").fill("Đối soát với bộ phận kinh doanh về số giao còn lại.");
        await btn(manager,"Lưu kết quả").click();
        await text(manager,"Đối soát với bộ phận kinh doanh về số giao còn lại.");
        assert.equal(await manager.locator('a[href="'+ordered+'"]').count(),1);
        mark("T10","Có đơn liên quan, người nhận xử lý và ghi kết quả theo từng đơn.");
        const pending=await draft(1);
        await goto(manager,pending);
        await btn(manager,"Duyệt đơn bán").click();
        await text(manager,"Kho đang xử lý chênh lệch kiểm kê");
        await state(manager,"NEW");

        await goto(manager,check);
        await field(manager,"Lý do duyệt").fill("Chờ đếm lại");
        await btn(manager,"Duyệt kiểm kê").click();
        await text(manager,"Cần hoàn tất lần đếm thứ hai");
        await goto(admin,check);
        await field(admin,"Số đếm lần 2").fill("96");
        await btn(admin,"Lưu số đếm lần 2").click();
        await text(admin,"Số đếm lần 2");
        mark("T04","Lưu hai lần đếm và ghi nhận hai người đếm khác nhau.");
        await field(admin,"Lý do duyệt").fill("Thử duyệt bằng người đếm");
        await btn(admin,"Duyệt kiểm kê").click();
        await text(admin,"Người duyệt phải khác người đã đếm");
        mark("T05","Máy chủ chặn người đếm tự duyệt.");

        await goto(manager,check);
        await field(manager,"Lý do duyệt").fill("Thiếu so với hàng giữ");
        await btn(manager,"Duyệt kiểm kê").click();
        await text(manager,"Tồn xác nhận thấp hơn lượng đã giữ");
        mark("T06","Tồn thực 96, giữ 97. Chặn duyệt đơn mới cho SKU và giữ nguyên số thực đếm.");

        await settings(a,2,true);
        await goto(manager,pending);
        await btn(manager,"Duyệt đơn bán").click();
        await state(manager,"NEW");
        await goto(manager,ordered);
        await manager.locator("summary").filter({hasText:"Hủy phần chưa xuất"}).click();
        await field(manager,"Lý do hủy phần chưa xuất").fill("Khách đồng ý đặt lại sau khi kho đối chiếu");
        await btn(manager,"Xác nhận hủy phần chưa xuất").click();
        await state(manager,"CANCELLED");
        assert.equal(Number(sql("SELECT Held FROM dbo.SalesAvailability WHERE WarehouseId="+a+" AND ProductId="+product)),0);
        await goto(manager,pending);
        await btn(manager,"Duyệt đơn bán").click();
        await text(manager,"Kho đang tạm dừng duyệt đơn bán mới");
        mark("T08","Tạm dừng duyệt đơn mới, giải phóng lượng giữ đang mở được.");

        await goto(manager,check);
        await field(manager,"Lý do duyệt").fill("Đối chiếu xong lượng cam kết");
        await btn(manager,"Duyệt kiểm kê").click();
        await state(manager,"APPROVED");
        await btn(manager,"Xác nhận chốt kiểm kê").click();
        await state(manager,"CLOSED");
        assert.equal(sql("SELECT Quantity FROM dbo.Stock WHERE WarehouseId="+a+" AND ProductId="+product),"96.00");

        const stale=await createCount(operator,95);
        sql("UPDATE dbo.Stock SET UpdatedAt=DATEADD(second,1,UpdatedAt) WHERE WarehouseId="+a+" AND ProductId="+product);
        await goto(manager,stale);
        await field(manager,"Lý do duyệt").fill("Thử dữ liệu cũ");
        await btn(manager,"Duyệt kiểm kê").click();
        await text(manager,"Tồn đã thay đổi từ lúc chụp");
        mark("T07","Chặn duyệt theo ảnh chụp cũ dù số lượng cuối vẫn bằng nhau.");
        writeFileSync(process.env.QLK_SALES_TEST_OUT+"/warehouse-pilot.json",JSON.stringify(tests,null,2));
    } finally {await browser.close();}
})().catch(error=>{console.error(error);process.exitCode=1});

