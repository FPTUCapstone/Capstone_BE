const {login,origin,dir,command,dep}=require('./next-login.cjs');
const fs=require('fs'), assert=require('assert/strict');
const [category,start='0',end='6',offset='0']=process.argv.slice(2);
const {service,poi,day:base}=JSON.parse(fs.readFileSync(dir+'/fixture.json')).find(x=>x.category===category);
const hotel=category==='Hotel';
async function run(){
 const browser=await dep('playwright').chromium.launch({executablePath:process.env.UAT_BROWSER});
 const pages={};let page,step,prefix=dir+'/'+category+'-login',id;
 const log=(...args)=>{const line=args.join(' ');if(!line.includes('/hubs/')){console.log(line);fs.appendFileSync(prefix+'.log',line+'\n')}};
 try{
 for(const role of ['traveler','provider','staff'])pages[role]=await login(browser,category,role,log);
 for(let i=Number(start);i<Number(end);i++){
 const policy=['PayAtVenue','Deposit','Full'][i%3],cfg={operations:i<3},direct=policy==='PayAtVenue';
 const day=new Date(Date.parse(base)+(i+Number(offset))*(hotel?3:1)*86400000).toISOString().slice(0,10);
 id=i===Number(start)?Number(process.argv[6])||undefined:undefined;prefix=dir+'/'+category+'-'+i;
 if(!id)fs.writeFileSync(prefix+'.log','');
 log(category,i,policy,day);
 if(!id)await command(policy,service,day);
 const open=async(role,view)=>{
   step=role+'-'+view;page=pages[role];
   const route={form:hotel?'/stays/'+poi:'/services/'+service,offers:'/provider/stays',requests:'/services/requests'+(id?'?booking='+id:'?tab='+(hotel?'stays':'Vehicle')),provider:'/provider/bookings/'+id,staff:'/admin/service-bookings/refunds'}[view];
   await page.goto(origin+route,{waitUntil:'domcontentloaded',timeout:90000});
 };
 const click=name=>page.getByRole('button',{name,exact:typeof name==='string'}).first().click();
 const check=async(name,label)=>{
   await page.getByText(name).first().waitFor();
   if(['confirmed','quality','closed-traveler','closed-provider','closed','no-refund'].includes(label))
      await page.screenshot({path:prefix+'-'+label+'.png',fullPage:true,timeout:18000});
   log('PASS',label);
 };
 const post=async(pattern,fn)=>{
   const [resp]=await Promise.all([page.waitForResponse(r=>r.request().method()==='POST'&&r.url().includes(pattern)),fn()]);
   assert(resp.ok(),(await resp.text()).slice(0,280));await resp.finished();
   if(['/service-booking-requests','/accept'].includes(pattern)){
     const d=await resp.json();id=d.id||d.bookingId;log('BOOKING',id);
   }
 };
 async function flow(){
    if(!id){await open('traveler','form');
    if(hotel){
      const end=new Date(Date.parse(day)+172800000).toISOString().slice(0,10);
      await page.fill('#stay-arrival',day);await page.fill('#stay-departure',end);
      await page.fill('#stay-contact-name','Mai UAT');await page.fill('#stay-contact','0905123456');
      await post('/stay-inquiries',()=>page.locator('button[type=submit]').last().click());
      await open('provider','offers');await click(/Soạn báo giá/);
      await page.locator('[id^=offer-room-]').first().selectOption(String(service));
      await page.locator('[id^=offer-price-]').first().fill('800000');
      await post('/offers',()=>click(/Gửi báo giá/));
      await open('traveler','requests');await click('Chấp nhận báo giá');
      await post('/accept',()=>click('Chấp nhận'));
    }else{
      await page.getByRole('radiogroup',{name:'Ngày nhận xe'}).getByRole('radio').last().click();
      await page.getByRole('radio',{name:/12:00/}).first().click();
      if(policy==='Deposit')await check(/trả trước 30% qua payOS/,'legacy-terms');
      await page.fill('#contact-name','Mai UAT');await page.fill('#contact-phone','0905123456');await page.fill('#contact-email','mai@example.test');
      await post('/service-booking-requests',()=>page.locator('button[type=submit]').last().click());
      await open('provider','provider');await check(/Xác nhận tiếp nhận/,'provider-before');
      await click(/Xác nhận tiếp nhận/);await post('/decision',()=>click(/Xác nhận đồng ý/));
    }
    assert(id);await open('traveler','requests');
    if(!direct){
      await check(/Giữ chỗ chờ thanh toán/,'waiting');await post('/'+id+'/payments/mock-complete',()=>click(/Thanh toán ngay/));
      await open('traveler','requests');
    }
    }else await open('traveler','requests');
    if(cfg.operations)await page.locator('[data-use="'+id+'"]').waitFor();
    await page.locator('#service-booking-'+id+'[aria-current=true]').waitFor();await check(/^Phiếu xác nhận dịch vụ$/,'confirmed');
    const slip=page.locator('#service-booking-'+id+' .tm-confirmation-slip').first();
    const price=hotel?800000:200000;
    const paid=direct?0:policy==='Full'?price:price*0.3;
    const fmt=n=>n.toLocaleString('vi-VN');
    const balance=await slip.getByText('Còn trả tại chỗ').evaluate(el=>el.nextElementSibling.textContent);
    assert(balance.includes(fmt(price-paid)),balance);
    if(!hotel){
      assert((await slip.innerText()).includes('500.000'));
      const pickup=await slip.getByText('Cần chuẩn bị khi nhận xe').evaluate(el=>el.nextElementSibling.textContent);
      assert(pickup.includes(fmt(price-paid+500000)));log('PICKUP',pickup)
    }
    if(direct)assert.equal(await page.getByRole('button',{name:/Thanh toán ngay/}).count(),0);
    log('BALANCE',price,paid,balance);
    if(cfg.operations){
      const act=async(role,a,note,amount)=>{
        await open(role,role==='traveler'?'requests':role);
        const card=page.locator('[data-use="'+id+'"]');
        await card.locator('[data-action="'+a+'"]').click();
        if(note)await card.locator('textarea').fill(note);
        // A stay's check-out charges are itemised (one line here); other amounts use the single amount field.
        if(amount!==undefined)await (a==='finish'&&hotel?card.getByLabel('Đơn giá 1'):card.locator('input[type=number]')).fill(String(amount));
        await post('/service-ops/',()=>card.locator('[data-save]').click());
        log('PASS',a,role,amount??'')
      };
      if(!hotel){
        await act('traveler','request','12 đường UAT, quận 1');
        if(direct)await act('provider','decline','Ngoài vùng phục vụ');
        else await act('provider','deliver');
      }
      await command('arrival',id);


      await act('provider','start',hotel?'Phòng 101, đủ tiện nghi, phiếu 021':'59-UAT 123, 500 km, đầy xăng, phiếu 021',price-paid+(hotel?0:500000));
      if(direct){
        await act('traveler','dispute','Cần kiểm tra lại số tiền thu');
        await act('staff','verify','Đã đối chiếu biên nhận có chữ ký');
      }else await act('traveler','receive');
      const damage=!hotel&&policy!=='Full';

      // H12/H19: the prepaid stay is checked out late with a published surcharge the traveler agrees to.
      const extra=hotel&&policy==='Full'?200000:0;
      await act('provider','finish',damage?'Trầy gương trái, ảnh đối chiếu số 001':extra?'Trả phòng 15:00, phụ thu trả muộn 3 giờ':'Đủ vật dụng, không tổn thất',damage?100000:extra);
      if(damage){
        await act('traveler','dispute','Gương đã có vết trầy trước đó');
        await act('staff','assess','Biên bản hai bên đồng ý chia đôi',50000);
      }else await act('traveler','agree');
      // Agreeing to the late fee is not proof of payment: the provider confirms it collected the amount.
      if(extra)await act('provider','collect');
      if(!hotel){
        const back=damage?450000:500000;
        await act('provider','repay','SEC-001',back);
        if(direct){
          await act('traveler','dispute','Chưa nhận lại tiền đảm bảo');
          await act('staff','retry','Giao dịch thất bại theo sao kê');
          await act('provider','repay','SEC-002',back);
        }
        await act('traveler','received');
      }
      await act('traveler','complain','Thời gian chờ nhận dịch vụ quá lâu');
      await open('staff','staff');await check(/Thời gian chờ nhận/,'quality');
      await act('staff','resolve','Đã xác minh và thống nhất biện pháp với khách');
      for(const r of ['traveler','provider']){
        await open(r,r==='traveler'?'requests':r);await check(/Đã xử lý phản ánh/,'closed-'+r);
      }
      return;
    }
    if(policy==='Full'){
      await open('provider','provider');await click(/Hủy yêu cầu này/);
      await page.fill('#w104-cancel-reason','UAT - nhà cung cấp tạm ngừng phục vụ');
      await post('/cancel',()=>click(/Xác nhận hủy/));await open('traveler','requests');
      await check(/tạm ngừng phục vụ/,'reason');
    }else{
      await click('Hủy đặt chỗ');await post('/cancel',()=>click('Xác nhận hủy'));
    }
    if(direct){
      await check(/Đã hủy bởi/,'direct');assert.equal(await page.getByText(/Đang chờ đối tác chuyển tiền/).count(),0);
      await open('staff','staff');await check(/Không có khoản hoàn/,'no-refund');
    }else{
      await check(/Đang chờ đối tác chuyển tiền/,'cancelled');
      const report=async ref=>{
        await open('provider','provider');await page.fill('#w104-refund-reference',ref);
        await post('/refund-confirmation',()=>click(/Xác nhận đã hoàn tiền/));
        await check(/Chờ xác nhận nhận tiền/,'reported-'+ref);
      };
      await report('FT-01');await open('traveler','requests');await check(/FT-01/,'transfer');
      await post('/refund-review',()=>click(/Báo chưa nhận đủ/));await check(/Đã yêu cầu đối soát/,'dispute');
      await open('staff','staff');await check(/Khách báo chưa nhận đủ/,'staff');
      await post('/refunds',()=>click(policy==='Full'?'Đã xác minh tiền đến':'Chuyển thất bại'));
      if(policy!=='Full'){
        await report('FT-02');await open('traveler','requests');await check(/FT-02/,'retry');
        await post('/refund-review',()=>click(/^Đã nhận/));
      }else await open('traveler','requests');
      await check(/^Đã hoàn /,'received');await open('staff','staff');await check(/Không có khoản hoàn/,'closed');
    }


 }
 await flow();
 const b=await command('check',id);
 assert.equal(b.PaymentPolicy,policy);
 assert.equal(b.Status,i<3?'Completed':'Cancelled');
 assert.equal(b.NeedsReview,false);
 if(i<3){assert.equal(b.Use.Stage,'Resolved');assert.equal(b.ActualAmount,b.TotalPrice+(hotel&&policy==='Full'?200000:0));assert.equal(b.Use.Balance,b.TotalPrice-b.AmountPaid);assert.equal(b.Use.Deduction,hotel||policy==='Full'?0:50000)}
 else assert.equal(b.RefundSettled,b.AmountPaid);
 log('SUCCESS',id,b.Status,b.TotalPrice,b.AmountPaid,b.RefundSettled);
 }
 }catch(e){
 log('FAILED',step,e.message.slice(0,550));
 if(page){log(new URL(page.url()).pathname,(await page.locator('body').innerText().catch(()=>'' )).slice(-1500));await page.screenshot({path:prefix+'-error.png'}).catch(()=>{})}
 process.exitCode=1
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exit(1)});
