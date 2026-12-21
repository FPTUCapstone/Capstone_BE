// Round 2 browser UAT (TRIPMATE_CLAUDE_SERVICE_FOLLOWUP.md): real Next.js + Kestrel + SQL Server, login through the UI,
// one page per role. Usage: node next-uat2.cjs R01 R03 ... | R | H | V | Y | all. Results: <fixture>/uat2-results.json.
// Y covers hotel guests, security and automatic late charges for stays and rentals.
// Test-only host commands (time shifts, competing holds, gateway callbacks) are logged as steps.
const {login,origin,dir,command,dep}=require('./next-login.cjs');
const fs=require('fs'),assert=require('assert/strict');
const fx=Object.fromEntries(JSON.parse(fs.readFileSync(dir+'/fixture.json')).map(x=>[x.category,x]));
const CAT={R:'Restaurant',H:'Hotel',V:'Vehicle'};
const resultsFile=dir+'/uat2-results.json';
const results=fs.existsSync(resultsFile)?JSON.parse(fs.readFileSync(resultsFile,'utf8')):{};
// The traveler calendar shows 30 days ahead: each category keeps its own day counter (persisted across runs).
const dayFile=dir+'/uat2-days.json';
const days=fs.existsSync(dayFile)?JSON.parse(fs.readFileSync(dayFile,'utf8')):{Restaurant:2,Vehicle:2,Hotel:2};
let dayIndex=0;
const P={};let ctx;
const log=(...a)=>{const l=a.join(' ');console.log(l);fs.appendFileSync(dir+'/uat2.log',l+'\n')};
const step=t=>{ctx.steps.push(t);log(ctx.code,'·',t)};
const fmt=n=>Number(n).toLocaleString('vi-VN');
const nextDay=cat=>{const d=new Date(Date.parse(fx[cat].day)+(days[cat]++ + dayIndex)*86400000).toISOString().slice(0,10);
 fs.writeFileSync(dayFile,JSON.stringify(days));return d};
const at=(day,h=12,m=0)=>new Date(`${day}T${String(h).padStart(2,'0')}:${String(m).padStart(2,'0')}:00+07:00`);
const local=d=>new Date(d.getTime()+7*3600000).toISOString().slice(0,16);
const page=(c,r)=>P[c+':'+r];

// The admin session lasts 15 minutes by design: a Staff page sent back to /admin/login signs in again through the UI.
async function go(pg,route){
 await pg.goto(origin+route,{waitUntil:'domcontentloaded',timeout:90000});
 if(new URL(pg.url()).pathname==='/admin/login'&&pg._email){
  await pg.locator('input[type=email]').first().waitFor();await pg.waitForTimeout(1500);
  await pg.locator('input[type=email]').first().fill(pg._email);await pg.locator('input[type=password]').first().fill(process.env.NEXT_UAT_PASSWORD);
  await pg.locator('form button[type=submit]').first().click();await pg.waitForURL(u=>u.pathname!=='/admin/login',{timeout:45000});
  log('RELOGIN staff (phiên quản trị 15 phút hết hạn)');
  await pg.goto(origin+route,{waitUntil:'domcontentloaded',timeout:90000});
 }
}
async function postOf(pg,pattern,fn){
 const [r]=await Promise.all([pg.waitForResponse(x=>x.request().method()==='POST'&&x.url().includes(pattern),{timeout:60000}),fn()]);
 const body=await r.text();return {ok:r.ok(),status:r.status(),body,json:()=>JSON.parse(body)};
}
async function must(pg,pattern,fn){const r=await postOf(pg,pattern,fn);assert(r.ok,pattern+' '+r.status+' '+r.body.slice(0,300));return r}
async function shot(pg,label){const f=`uat2-${ctx.code}-${label}.png`;await pg.screenshot({path:dir+'/'+f,fullPage:true,timeout:20000}).catch(()=>{});ctx.evidence.push(f)}
async function see(pg,text,label){await pg.getByText(text).first().waitFor({timeout:45000});if(label)await shot(pg,label);step('thấy: '+text)}
async function check(id,expect){
 const b=await command('check',id);
 for(const [k,v] of Object.entries(expect)){
  const actual=k.split('.').reduce((o,p)=>o?.[p],b);
  assert.deepEqual(actual,v,`SR-${id} ${k}: ${JSON.stringify(actual)} ≠ ${JSON.stringify(v)}`);
 }
 step(`DB SR-${id} ${JSON.stringify(expect)}`);ctx.bookings.add(id);return b;
}
const views={traveler:id=>'/services/requests?booking='+id,provider:id=>'/provider/bookings/'+id,providerB:id=>'/provider/bookings/'+id,
 staff:()=>'/admin/service-bookings/refunds',staff2:()=>'/admin/service-bookings/refunds'};
function pageOf(cat,role){return role.startsWith('staff')?P['all:'+role]:page(cat,role)}
// One step of the service record through the ServiceOps card.
async function act(cat,role,id,action,{note,amount,lines,expectFail}={}){
 const pg=pageOf(cat,role);await go(pg,views[role](id));
 const card=pg.locator(`[data-use="${id}"]`);await card.locator(`[data-action="${action}"]`).click();
 if(lines)for(let i=0;i<lines.length;i++){
  if(i>0)await card.getByRole('button',{name:'Thêm khoản'}).click();
  const l=lines[i];await card.getByLabel('Tên khoản '+(i+1)).fill(l.name);await card.getByLabel('Loại khoản '+(i+1)).selectOption(l.kind);
  await card.getByLabel('Số lượng '+(i+1)).fill(String(l.quantity));await card.getByLabel('Đơn giá '+(i+1)).fill(String(l.unitPrice));
 }
 if(note)await card.locator('textarea').fill(note);
 // Fixed amounts (hand-over, repay, collect) are shown, not typed.
 if(amount!==undefined&&await card.locator('input[type=number]').count())await card.locator('input[type=number]').fill(String(amount));
 const r=await postOf(pg,'/service-ops/',()=>card.locator('[data-save]').click());
 if(expectFail){assert(!r.ok,action+' should fail');step(`${role} ${action} bị từ chối (${r.status})`);return r}
 assert(r.ok,`${role} ${action} ${r.status} ${r.body.slice(0,300)}`);step(`${role} ${action}${amount!==undefined?' '+fmt(amount):''}${lines?' bảng kê '+lines.length+' dòng':''}`);return r;
}
// Change requests through the ServiceChanges section.
async function propose(cat,role,id,{start,end,quantity,guests,serviceId,amount,note='Đề xuất UAT'},hotel){
 const pg=page(cat,role);await go(pg,views[role](id));
 const sec=pg.locator(`[data-changes="${id}"]`);await sec.locator('[data-propose]').click();
 if(start)await sec.getByLabel(hotel?'Ngày nhận phòng':'Bắt đầu (giờ Việt Nam)').fill(start);
 if(end)await sec.getByLabel(hotel?'Ngày trả phòng':'Kết thúc (giờ Việt Nam)').fill(end);
 if(quantity)await sec.getByLabel(cat==='Restaurant'?'Số khách':hotel?'Số phòng':'Số xe').fill(String(quantity));
 if(guests!==undefined)await sec.locator('[data-guests]').fill(String(guests));
 if(serviceId)await sec.getByLabel(hotel?'Loại phòng':'Dịch vụ').selectOption(String(serviceId));
 if(amount!==undefined)await sec.getByLabel(/Giá mới do đối tác báo/).fill(String(amount));
 await sec.getByLabel('Ghi chú cho bên còn lại').fill(note);
 return postOf(pg,'/changes',()=>sec.locator('[data-send]').click());
}
async function decide(cat,role,id,decision){
 const pg=page(cat,role);await go(pg,views[role](id));
 const sec=pg.locator(`[data-changes="${id}"]`);await sec.locator(`[data-decision="${decision}"]`).first().click();
 await shot(pg,'change-confirm-'+decision);
 return postOf(pg,'/changes/',()=>sec.locator('[data-confirm]').click());
}
async function fillContact(pg){await pg.fill('#contact-name','Mai UAT');await pg.fill('#contact-phone','0905123456');await pg.fill('#contact-email','mai@example.test')}
async function accept(cat,id){
 const pv=page(cat,'provider');await go(pv,'/provider/bookings/'+id);
 await pv.getByRole('button',{name:/Xác nhận tiếp nhận/}).first().click();
 await must(pv,'/decision',()=>pv.getByRole('button',{name:/Xác nhận đồng ý/}).first().click());step('đối tác chấp nhận SR-'+id);
}
async function pay(cat,id){
 const t=page(cat,'traveler');await go(t,views.traveler(id));
 await see(t,/Giữ chỗ chờ thanh toán/,'waiting');
 await must(t,'/'+id+'/payments/mock-complete',()=>t.getByRole('button',{name:/Thanh toán ngay/}).first().click());step('khách thanh toán (payOS mock) SR-'+id);
}
async function bookSlot(cat,{policy='PayAtVenue',quantity=4,note,itinerary,returnLocal,day,traveler='traveler',skipAccept}={}){
 day=day??nextDay(cat);await command(policy,fx[cat].service,day);ctx.days.push([cat,day]);step(`mở khung ${day} 12:00 (${policy})`);
 const t=page(cat,traveler);await go(t,'/services/'+fx[cat].service+(itinerary?'?itineraryId='+itinerary:''));
 await t.getByRole('radiogroup',{name:cat==='Vehicle'?'Ngày nhận xe':'Ngày đến'}).getByRole('radio',{name:new RegExp(day.split('-').reverse().join('/'))}).click();
 await t.getByRole('radio',{name:/12:00/}).first().click();
 for(let k=1;k<quantity;k++)await t.getByRole('button',{name:'Tăng số lượng'}).click();
 if(returnLocal)await t.fill('#return-time',returnLocal);
 if(note)await t.locator('textarea').last().fill(note);
 await fillContact(t);
 const r=await must(t,'/service-booking-requests',()=>t.locator('button[type=submit]').last().click());
 const id=r.json().id;ctx.bookings.add(id);step(`${traveler} gửi yêu cầu SR-${id} (${quantity})`);
 if(skipAccept)return id;
 await accept(cat,id);if(policy==='Full')await pay(cat,id);return id;
}
async function bookStay(cat='Hotel',{policy='PayAtVenue',nights=2,rooms=1,price=800000,arrival,expectFail,itinerary,noPay,guests,changeTerms}={}){
 const day=arrival??nextDay('Hotel');await command(policy,fx.Hotel.service,day);
 const end=new Date(Date.parse(day)+nights*86400000).toISOString().slice(0,10);
 const t=page('Hotel','traveler');await go(t,'/stays/'+fx.Hotel.poi+(itinerary?'?itineraryId='+itinerary:''));
 await t.fill('#stay-arrival',day);await t.fill('#stay-departure',end);await t.fill('#stay-contact-name','Mai UAT');await t.fill('#stay-contact','0905123456');
 if(guests!==undefined)await t.fill('#stay-guests',String(guests));
 const inquiry=(await must(t,'/stay-inquiries',()=>t.locator('button[type=submit]').last().click())).json().id;
 step(`khách hỏi phòng #${inquiry} ${day}→${end}`);
 const pv=page('Hotel','provider');await go(pv,'/provider/stays?requestId='+inquiry);
 await pv.getByRole('button',{name:/Soạn báo giá/}).first().click();
 await pv.locator('#offer-room-'+inquiry).selectOption(String(fx.Hotel.service));
 await pv.locator('#offer-qty-'+inquiry).fill(String(rooms));await pv.locator('#offer-price-'+inquiry).fill(String(price));
 await must(pv,'/offers',()=>pv.getByRole('button',{name:/Gửi báo giá/}).first().click());step(`đối tác báo giá ${rooms} phòng ${fmt(price)}`);
 await go(t,'/services/requests?tab=stays');await t.getByRole('button',{name:'Chấp nhận báo giá'}).first().click();
 if(changeTerms)assert.equal(await command('terms',fx.Hotel.service,'enable'),'enabled');
 const r=await postOf(t,'/accept',()=>t.getByRole('button',{name:'Chấp nhận',exact:true}).click());
 if(changeTerms)assert.equal(r.status,409,'expected stale quote conflict: '+r.status);
 if(expectFail){assert(!r.ok,'offer acceptance should fail');step('chấp nhận báo giá bị từ chối '+r.status);await shot(t,'offer-refused');return {inquiry}}
 assert(r.ok,'/accept '+r.status+' '+r.body.slice(0,200));
 const id=r.json().id||r.json().bookingId;ctx.bookings.add(id);step('khách chấp nhận báo giá → SR-'+id);
 if(policy==='Full'&&!noPay)await pay('Hotel',id);
 return {id,inquiry,day,end};
}
async function arrive(id,cmd='arrival',arg=''){await command(cmd,id,arg);step(`(thử nghiệm) đặt thời gian đơn SR-${id}: ${cmd} ${arg}`)}
async function handover(cat,id,{note,amount}={}){
 const b=await command('check',id);const collect=b.Use.Balance+b.Use.Security;
 await act(cat,'provider',id,'start',{note:note??(cat==='Hotel'?'Phòng 101, đủ tiện nghi, phiếu 021':'59-UAT 123, 500 km, đầy xăng, phiếu 021')});
 await act(cat,'traveler',id,'receive');return collect;
}
async function returnAndSettle(cat,id,{lines,deduction=0}={}){
 if(cat==='Hotel')await act(cat,'provider',id,'finish',{note:lines?'Trả phòng, phụ thu theo bảng kê đính kèm':'Đủ vật dụng, không phụ thu',lines:lines??[{name:'Phụ thu',kind:'surcharge',quantity:1,unitPrice:0}]});
 else await act(cat,'provider',id,'finish',{note:deduction?'Trầy gương trái, ảnh đối chiếu số 001':'Đủ vật dụng, không tổn thất',amount:deduction});
 await act(cat,'traveler',id,'agree');
}
async function cancelByTraveler(cat,id){
 const t=page(cat,'traveler');await go(t,views.traveler(id));
 await t.getByRole('button',{name:/Hủy (đặt chỗ|yêu cầu)/}).first().click();await shot(t,'cancel-dialog');
 await must(t,'/cancel',()=>t.getByRole('button',{name:'Xác nhận hủy'}).click());step('khách hủy SR-'+id);
}
async function cancelByProvider(cat,id,reason='Nhà cung cấp tạm ngừng phục vụ UAT'){
 const pv=page(cat,'provider');await go(pv,views.provider(id));await pv.getByRole('button',{name:/Hủy yêu cầu này/}).click();
 await pv.fill('#w104-cancel-reason',reason);await must(pv,'/cancel',()=>pv.getByRole('button',{name:/Xác nhận hủy/}).click());step('đối tác hủy SR-'+id);
}
async function settleRefund(cat,id,amount,{fail}={}){
 const report=async ref=>{const pv=page(cat,'provider');await go(pv,views.provider(id));await pv.fill('#w104-refund-reference',ref);
  await must(pv,'/refund-confirmation',()=>pv.getByRole('button',{name:/Xác nhận đã hoàn tiền/}).click());step('đối tác báo đã hoàn '+ref)};
 const t=page(cat,'traveler');
 await report('FT-'+id+'-1');
 if(fail){
  await go(t,views.traveler(id));await must(t,'/refund-review',()=>t.locator('#service-booking-'+id).getByRole('button',{name:/Báo chưa nhận đủ/}).click());step('khách báo chưa nhận');
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Khách báo chưa nhận đủ/,'refund-staff');
  await must(s,'/refunds',()=>s.getByRole('button',{name:'Chuyển thất bại'}).first().click());step('Staff: chuyển thất bại');
  await report('FT-'+id+'-2');
 }
 await go(t,views.traveler(id));await must(t,'/refund-review',()=>t.locator('#service-booking-'+id).getByRole('button',{name:/^Đã nhận/}).click());
 await see(t,new RegExp('Đã hoàn '+fmt(amount).replace(/\./g,'\\.')),'refund-received');
}
async function intruders(cat,id){
 const other=P[cat+':other'];await go(other,'/services/requests?booking='+id);
 await other.getByText(new RegExp('Không tìm thấy yêu cầu #?'+id)).first().waitFor();await shot(other,'other-traveler');
 assert.equal(await other.locator('#service-booking-'+id).count(),0);step('Traveler khác: không thấy đơn SR-'+id);
 const pb=page(cat,'providerB');await go(pb,'/provider/bookings/'+id);
 await pb.getByText(/không có quyền xem yêu cầu này/).first().waitFor();await shot(pb,'provider-b');
 assert.equal(await pb.getByText('Mai UAT').count(),0);step('Provider B: không mở được đơn SR-'+id);
 const r=await pb.request.get(origin+'/api/provider/service-ops/'+id);assert(!r.ok());step('Provider B gọi API service-ops: '+r.status());
}

// Configure only the current fixture. Always restore the original listing; the booking keeps its quoted terms.
async function withTerms(cat,fn){
 const service=fx[cat].service;
 assert.equal(await command('terms',service,'enable'),'enabled');
 step('(thử nghiệm) '+cat+' phí 50.000/giờ, miễn 15 phút, trần 150.000 mỗi đơn vị');
 try{return await fn()}finally{assert.equal(await command('terms',service,'restore'),'restored')}
}
async function securedStay({rooms=1,policy='PayAtVenue'}={}){
 const price=400000*rooms;
 const {id}=await withTerms('Hotel',()=>bookStay('Hotel',{policy,nights:1,price,rooms,guests:2}));
 const balance=policy==='Full'?0:price;
 await check(id,{Quantity:rooms,TotalPrice:price,AmountPaid:price-balance,'Use.Security':300000*rooms,'Use.Balance':balance});
 await arrive(id);await handover('Hotel',id);
 const b=await check(id,{'Use.Stage':'Active','Use.Collected':balance});
 assert.equal(b.Use.Entries.find(e=>e.Action==='start').Amount,balance+300000*rooms);
 const t=page('Hotel','traveler');await go(t,views.traveler(id));
 await t.locator(`[data-use="${id}"]`).getByText(new RegExp(fmt(300000*rooms))).first().waitFor();
 await shot(t,'check-in-security');
 return id;
}
async function checkLate(cat,id,minutes,manual,late,security){
 assert.equal(await command('minuteslate',id,String(minutes)),'shifted');
 step(`(thử nghiệm) kết thúc cách đây ${minutes} phút`);
 const note=manual?'Vỡ kính, đối chiếu biên bản và ảnh hiện trạng':'Trả nguyên trạng, kiểm tra giờ trả thực tế';
 await act(cat,'provider',id,'finish',cat==='Hotel'?
  {note,lines:[{name:manual?'Bồi thường kính':'Không có phụ thu khác',kind:manual?'damage':'surcharge',quantity:1,unitPrice:manual}]}:
  {note,amount:manual});
 await check(id,{'Use.Stage':'Condition','Use.LateFee':late,'Use.Bill':manual+late,'Use.Deduction':Math.min(manual+late,security)});
 const t=page(cat,'traveler');await go(t,views.traveler(id));
 const card=t.locator(`[data-use="${id}"]`);await card.locator('[data-action="agree"]').waitFor();
 if(late)await card.locator('[data-late-fee]').filter({hasText:fmt(late)}).first().waitFor();
 await shot(t,'bill-security');
}
async function repaySecurity(cat,id,amount,retry=false){
 await check(id,{'Use.Stage':'Repay',Status:'Confirmed'});
 await act(cat,'provider',id,'repay',{note:`SEC-${id}-1`});
 await check(id,{'Use.Stage':'Refund',Status:'Confirmed'});
 if(retry){
  await act(cat,'traveler',id,'dispute',{note:'Chưa nhận lại tiền bảo đảm, vui lòng đối chiếu'});
  await check(id,{'Use.Issue':'Refund',NeedsReview:true});
  await act(cat,'staff',id,'retry',{note:'Sao kê cho thấy lệnh hoàn bị trả lại, đề nghị thử lại'});
  await check(id,{'Use.Stage':'Repay',NeedsReview:false});
  await act(cat,'provider',id,'repay',{note:`SEC-${id}-2`});
 }
 const t=page(cat,'traveler');await go(t,views.traveler(id));
 await t.locator(`[data-use="${id}"]`).getByText(new RegExp(fmt(amount))).first().waitFor();await shot(t,'security-repay');
 await act(cat,'traveler',id,'received');
 const b=await check(id,{Status:'Completed','Use.Stage':'Closed',NeedsReview:false});
 assert.deepEqual(b.Use.Entries.filter(e=>e.Action==='repay').map(e=>e.Amount),retry?[amount,amount]:[amount]);
}
const S={
 // ---------------- Restaurant ----------------
 R01:async()=>{ // + R18 (bill above estimate), R17 (actual guest count)
  const id=await bookSlot('Restaurant',{quantity:4,note:'Cần ghế trẻ em; dị ứng hải sản'});
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));await see(pv,/Cần ghế trẻ em/,'provider-special-request');
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/^Phiếu xác nhận dịch vụ$/,'slip');
  await arrive(id);
  await act('Restaurant','provider',id,'seat',{note:'3 khách đến (đặt 4), bàn 7, đã có ghế trẻ em'});
  await act('Restaurant','provider',id,'bill',{note:'Gọi thêm lẩu, có phụ thu phòng riêng',lines:[
   {name:'Lẩu hải sản',kind:'item',quantity:2,unitPrice:400000},{name:'Nước ngọt',kind:'item',quantity:4,unitPrice:50000},
   {name:'Phụ thu phòng riêng',kind:'surcharge',quantity:1,unitPrice:100000}]});
  await go(t,views.traveler(id));await see(t,/Chờ khách xác nhận hóa đơn/,'bill-traveler');
  await act('Restaurant','traveler',id,'agree');
  for(const r of ['traveler','provider']){const pg=page('Restaurant',r);await go(pg,views[r](id));await see(pg,/Còn phải thanh toán/,'payment-'+r)}
  await check(id,{Status:'Confirmed','Use.Stage':'Payment','Use.Due':1100000});
  await act('Restaurant','provider',id,'collect');
  await go(t,views.traveler(id));await see(t,/Đã thanh toán theo hóa đơn/,'closed');
  await check(id,{Status:'Completed',ActualAmount:1100000,CommissionAmount:100000,'Use.Collected':1100000});
 },
 R03:async()=>{ // + R19, R22
  const id=await bookSlot('Restaurant',{policy:'Full',quantity:4});
  await arrive(id);await act('Restaurant','provider',id,'seat',{note:'3 khách, bàn 2'});
  await act('Restaurant','provider',id,'bill',{note:'Chỉ 3 suất combo được dùng',lines:[{name:'Combo',kind:'item',quantity:3,unitPrice:200000}]});
  await act('Restaurant','traveler',id,'agree');
  await check(id,{Status:'Completed',ActualAmount:600000,AmountPaid:800000,RefundAmount:200000,RefundStatus:'Pending'});
  await settleRefund('Restaurant',id,200000);
  await check(id,{RefundStatus:'Completed',RefundSettled:200000});
 },
 R29:async()=>{
  const id=await bookSlot('Restaurant',{skipAccept:true,note:'Cần bàn riêng ở tầng trệt cho người dùng xe lăn'});
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));
  await see(pv,/Cần bàn riêng ở tầng trệt/,'special-request');
  await pv.getByRole('button',{name:'Từ chối yêu cầu'}).first().click();
  await pv.fill('#w104-rejection-reason','Không còn bàn phù hợp ở tầng trệt');
  await must(pv,'/decision',()=>pv.getByRole('button',{name:'Xác nhận từ chối'}).click());
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));
  await see(t,/Không còn bàn phù hợp ở tầng trệt/,'special-request-rejected');
  await check(id,{Status:'Rejected',AmountPaid:0});
 },
 R04:async()=>{
  const id=await bookSlot('Restaurant',{skipAccept:true});
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));await pv.getByRole('button',{name:'Từ chối yêu cầu'}).first().click();
  await pv.fill('#w104-rejection-reason','Nhà hàng kín chỗ tối nay');await must(pv,'/decision',()=>pv.getByRole('button',{name:'Xác nhận từ chối'}).click());
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/Nhà hàng kín chỗ tối nay/,'rejected');
  await check(id,{Status:'Rejected'});
 },
 R05:async()=>{ // + R06
  const id=await bookSlot('Restaurant',{skipAccept:true});const day=new Date(Date.parse((await command('check',id)).StartAtUtc)+7*3600000).toISOString().slice(0,10);
  const next=new Date(Date.parse(day)+86400000).toISOString().slice(0,10);await command('PayAtVenue',fx.Restaurant.service,next);
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));await pv.getByRole('button',{name:'Từ chối yêu cầu'}).first().click();
  await pv.fill('#w104-rejection-reason','Hết bàn khung 12:00');await pv.fill('#w104-suggested-start',next+'T12:00');
  await must(pv,'/decision',()=>pv.getByRole('button',{name:'Xác nhận từ chối'}).click());step('đối tác từ chối kèm đề xuất '+next+' 12:00');
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/Nhà cung cấp đề xuất 12:00/,'suggested');
  await t.getByRole('button',{name:'Đồng ý giờ này'}).click();const dialog=t.getByRole('dialog');await dialog.waitFor();
  assert((await dialog.innerText()).includes('800.000'));await shot(t,'suggestion-dialog');
  const r=await must(t,'/suggestion/accept',()=>t.getByRole('button',{name:'Đồng ý và tạo đơn mới'}).click());
  const created=r.json().id;step('đơn mới SR-'+created);await see(t,/Đã tạo đơn mới/,'accepted');
  await check(created,{Status:'Confirmed',TotalPrice:800000});await check(id,{Status:'Rejected'});
 },
 R07:async()=>{
  const id=await bookSlot('Restaurant',{skipAccept:true});const day=new Date(Date.parse((await command('check',id)).StartAtUtc)+7*3600000).toISOString().slice(0,10);
  const next=new Date(Date.parse(day)+86400000).toISOString().slice(0,10);await command('PayAtVenue',fx.Restaurant.service,next);
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));await pv.getByRole('button',{name:'Từ chối yêu cầu'}).first().click();
  await pv.fill('#w104-rejection-reason','Hết bàn khung 12:00');await pv.fill('#w104-suggested-start',next+'T12:00');
  await must(pv,'/decision',()=>pv.getByRole('button',{name:'Xác nhận từ chối'}).click());
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await t.getByRole('button',{name:'Không nhận giờ này'}).click();
  await must(t,'/suggestion/decline',()=>t.getByRole('button',{name:'Không nhận giờ này'}).last().click());
  await see(t,/không nhận giờ đề xuất/,'declined');assert.equal(await t.getByRole('button',{name:'Đồng ý giờ này'}).count(),0);
  await check(id,{Status:'Rejected','Use.Suggested':null});
 },
 R08:async()=>{
  const id=await bookSlot('Restaurant',{quantity:4});
  const r=await propose('Restaurant','traveler',id,{quantity:6,note:'Thêm 2 khách'});assert(r.ok,r.body);step('khách đề xuất 6 khách');
  await check(id,{Quantity:4});
  const d=await decide('Restaurant','provider',id,'accept');assert(d.ok,d.body);step('đối tác đồng ý');
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/Đã áp dụng/,'changed');
  await check(id,{Quantity:6,TotalPrice:1200000});
 },
 R09:async()=>{
  const id=await bookSlot('Restaurant',{quantity:4});
  const r=await propose('Restaurant','traveler',id,{quantity:30,note:'Thêm 26 khách cho tiệc'});
  assert(!r.ok);step('đề xuất 30 khách bị từ chối '+r.status);
  const t=page('Restaurant','traveler');await see(t,/không còn đủ chỗ/,'over-capacity');
  await check(id,{Quantity:4,Status:'Confirmed'});
 },
 R10:async()=>{
  const day=nextDay('Restaurant');
  const a=await bookSlot('Restaurant',{quantity:12,day,skipAccept:true});
  const b=await bookSlot('Restaurant',{quantity:12,day,skipAccept:true,traveler:'other'});
  const p1=page('Restaurant','provider'),p2=page('Restaurant','provider2');
  for(const [pg,id] of [[p1,a],[p2,b]]){await go(pg,'/provider/bookings/'+id);await pg.getByRole('button',{name:/Xác nhận tiếp nhận/}).first().click()}
  const [r1,r2]=await Promise.all([postOf(p1,'/decision',()=>p1.getByRole('button',{name:/Xác nhận đồng ý/}).first().click()),
   postOf(p2,'/decision',()=>p2.getByRole('button',{name:/Xác nhận đồng ý/}).first().click())]);
  step(`hai lượt duyệt đồng thời: ${r1.status} / ${r2.status}`);await shot(p1,'accept-1');await shot(p2,'accept-2');
  assert.equal([r1.ok,r2.ok].filter(Boolean).length,1,'exactly one accept');
  const sa=(await command('check',a)).Status,sb=(await command('check',b)).Status;
  assert.deepEqual([sa,sb].sort(),['Confirmed','PendingConfirmation']);step('DB: '+sa+' / '+sb);ctx.bookings.add(a);ctx.bookings.add(b);
 },
 R11:async()=>{
  const id=await bookSlot('Restaurant',{skipAccept:true});await cancelByTraveler('Restaurant',id);
  await check(id,{Status:'Cancelled',RefundStatus:'None',AmountPaid:0});
 },
 R12:async()=>{
  const id=await bookSlot('Restaurant',{policy:'Full',quantity:2});await cancelByTraveler('Restaurant',id);
  await check(id,{Status:'Cancelled',RefundAmount:400000,RefundStatus:'Pending'});await settleRefund('Restaurant',id,400000);
  await check(id,{RefundStatus:'Completed'});
 },
 R13:async()=>{
  const id=await bookSlot('Restaurant',{policy:'Full',quantity:2});await cancelByProvider('Restaurant',id,'Nhà hàng đóng cửa đột xuất do mất điện');
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/đóng cửa đột xuất/,'provider-cancel');
  await check(id,{Status:'Cancelled',CancelledBy:'Provider',RefundAmount:400000});
 },
 R14:async()=>{
  const id=await bookSlot('Restaurant',{quantity:2});await arrive(id,'soon','-10');
  const pv=page('Restaurant','provider');await go(pv,views.provider(id));
  const card=pv.locator(`[data-use="${id}"]`);await card.locator('[data-action="seat"]').waitFor();
  assert.equal(await card.locator('[data-action="noshow"]').count(),0,'no-show must wait for the 15-minute hold');await shot(pv,'late-in-hold');
  step('10 phút trễ: chỉ có "nhận bàn", chưa có "khách không đến"');
  await act('Restaurant','provider',id,'seat',{note:'Khách đến trễ 10 phút, vẫn giữ bàn'});await check(id,{'Use.Stage':'Seated'});
 },
 R15:async()=>{
  const id=await bookSlot('Restaurant',{quantity:2});await arrive(id,'late');
  await act('Restaurant','provider',id,'noshow',{note:'Đã gọi 2 lần, khách không nghe máy'});
  await act('Restaurant','traveler',id,'contest',{note:'Tôi đến lúc 12:10 nhưng bàn đã giao cho khách khác'});
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Khách phản đối ghi nhận vắng mặt/,'staff-case');
  await act('Restaurant','staff',id,'uphold',{note:'Đối chiếu camera và nhật ký gọi điện của nhà hàng'});
  await check(id,{Status:'NoShow',CommissionAmount:0,NeedsReview:false});
 },
 R16:async()=>{ // + R23, R25
  const id=await bookSlot('Restaurant',{policy:'Full',quantity:4});await arrive(id);
  await act('Restaurant','traveler',id,'unserved',{note:'Nhà hàng báo hết bàn dù đã xác nhận'});
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Báo không được nhận bàn/,'staff-case');
  await act('Restaurant','staff',id,'verify',{note:'Nhà hàng xác nhận đã giao bàn cho khách khác'});
  await check(id,{Status:'Cancelled',CancelledBy:'Provider',RefundAmount:800000});
  await settleRefund('Restaurant',id,800000,{fail:true});await check(id,{RefundStatus:'Completed',RefundSettled:800000});
 },
 R20:async()=>{
  const id=await bookSlot('Restaurant',{quantity:4});await arrive(id);await act('Restaurant','provider',id,'seat',{note:'4 khách, phòng riêng'});
  await act('Restaurant','provider',id,'bill',{note:'Thực đơn và phụ thu phòng riêng',lines:[
   {name:'Thực đơn',kind:'item',quantity:4,unitPrice:200000},{name:'Phụ thu phòng riêng',kind:'surcharge',quantity:1,unitPrice:300000}]});
  await act('Restaurant','traveler',id,'dispute',{note:'Không được báo trước phụ thu phòng riêng'});
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Hóa đơn bị phản đối/,'staff-case');
  await act('Restaurant','staff',id,'assess',{note:'Phụ thu không được công bố trước khi đặt',amount:800000});
  await check(id,{Status:'Confirmed','Use.Stage':'Payment','Use.Due':800000});
  await act('Restaurant','provider',id,'collect');await check(id,{Status:'Completed',ActualAmount:800000,CommissionAmount:80000});
 },
 R21:async()=>{ // + second Staff concurrency
  const id=await bookSlot('Restaurant',{quantity:4});await arrive(id);await act('Restaurant','provider',id,'seat',{note:'4 khách, bàn 3'});
  await act('Restaurant','provider',id,'bill',{note:'Hóa đơn như dự kiến',lines:[{name:'Thực đơn',kind:'item',quantity:4,unitPrice:200000}]});
  await act('Restaurant','traveler',id,'agree');
  await act('Restaurant','traveler',id,'paid',{note:'Đã chuyển khoản 800.000 lúc 13:05'});
  for(const r of ['traveler','provider']){const pg=page('Restaurant',r);await go(pg,views[r](id));await see(pg,/Khách báo đã thanh toán, chờ đối tác xác nhận/,'reported-'+r)}
  await check(id,{Status:'Confirmed','Use.Reported':true,'Use.Collected':0});
  await act('Restaurant','provider',id,'unpaid',{note:'Chưa thấy tiền về tài khoản'});
  const s1=P['all:staff'],s2=P['all:staff2'];await go(s1,views.staff());await go(s2,views.staff());
  await see(s1,/Đối chiếu thanh toán/,'staff1');
  const card2=s2.locator(`[data-use="${id}"]`);await card2.locator('[data-action="collected"]').click();
  await card2.locator('textarea').fill('Sao kê ngân hàng có giao dịch 800.000 lúc 13:05');
  const c1=s1.locator(`[data-use="${id}"]`);await c1.locator('[data-action="unpaid"]').click();await c1.locator('textarea').fill('Khách không cung cấp chứng từ');
  await must(s2,'/service-ops/',()=>card2.locator('[data-save]').click());step('Staff 2 xác nhận đã thu (có sao kê)');
  const late=await postOf(s1,'/service-ops/',()=>c1.locator('[data-save]').click());assert(!late.ok,'stale Staff decision must fail');
  await shot(s1,'staff1-conflict');step('Staff 1 gửi quyết định trên dữ liệu cũ bị từ chối '+late.status);
  await check(id,{Status:'Completed','Use.Collected':800000,'Use.Outstanding':0});
 },
 R24:async()=>{
  const id=await bookSlot('Restaurant',{quantity:2});await arrive(id);await act('Restaurant','provider',id,'seat',{note:'2 khách, bàn 1'});
  await act('Restaurant','provider',id,'bill',{note:'Hóa đơn như dự kiến',lines:[{name:'Thực đơn',kind:'item',quantity:2,unitPrice:200000}]});
  await act('Restaurant','traveler',id,'agree');await act('Restaurant','provider',id,'collect');
  await act('Restaurant','traveler',id,'complain',{note:'Món ra chậm 45 phút, phục vụ thiếu'});
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Món ra chậm/,'staff-case');
  await act('Restaurant','staff',id,'resolve',{note:'Đã làm việc với nhà hàng, tặng voucher lần sau'});await check(id,{'Use.Stage':'Resolved',NeedsReview:false});
 },
 R26:async()=>{
  const id=await bookSlot('Restaurant',{policy:'Full',quantity:2,skipAccept:true});await accept('Restaurant',id);
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));
  // Open the payOS link but stop before the mock checkout completes it: the traveler is "in the middle of paying".
  await t.route('**/payments/mock-complete',route=>route.abort());
  await must(t,'/'+id+'/payments',()=>t.getByRole('button',{name:/Thanh toán ngay/}).first().click()).catch(()=>{});
  await t.unroute('**/payments/mock-complete');step('khách mở liên kết thanh toán (chưa trả)');
  await arrive(id,'paydeadline');step('lifecycle: '+await command('lifecycle',0));
  await go(t,views.traveler(id));await see(t,/Hết hạn thanh toán/,'expired');
  const cb=await command('callback',id,'late');step('callback payOS đến sau hạn: '+cb);
  await go(t,views.traveler(id));await see(t,/Đang chờ đối tác chuyển tiền|đối tác đang hoàn/i,'late-refund');
  await check(id,{Status:'Cancelled',RefundStatus:'Pending',RefundAmount:400000});
 },
 R27:async()=>{
  const id=await bookSlot('Restaurant',{quantity:2});
  const t=page('Restaurant','traveler');await go(t,'/services/requests?tab=Restaurant');
  await t.getByRole('button',{name:'Thông báo',exact:true}).first().click();
  const msg=t.locator('li button[aria-label]').filter({hasText:new RegExp('SR-'+id)}).first();await msg.waitFor({timeout:20000});await msg.click();
  await t.waitForURL(u=>u.searchParams.get('booking')===String(id));await t.locator('#service-booking-'+id+'[aria-current=true]').waitFor();
  await shot(t,'bell');step('bấm thông báo mở đúng SR-'+id+' tab '+new URL(t.url()).searchParams.get('tab'));
 },
 R28:async()=>{const id=await bookSlot('Restaurant',{quantity:2});await intruders('Restaurant',id)},
 R30:async()=>{
  const itinerary=await command('itinerary',fx.Restaurant.traveler);step('lịch trình #'+itinerary);
  const id=await bookSlot('Restaurant',{quantity:2,itinerary});
  const t=page('Restaurant','traveler');await go(t,'/itinerary/'+itinerary);await see(t,/Dịch vụ đã xác nhận/,'itinerary');
  const day=new Date(Date.parse((await command('check',id)).StartAtUtc)+7*3600000).toISOString().slice(0,10);
  const next=new Date(Date.parse(day)+86400000).toISOString().slice(0,10);await command('PayAtVenue',fx.Restaurant.service,next);
  const r=await propose('Restaurant','traveler',id,{start:next+'T12:00',end:next+'T14:00',note:'Đổi sang ngày hôm sau theo lịch trình mới'});assert(r.ok,r.body);
  const d=await decide('Restaurant','provider',id,'accept');assert(d.ok,d.body);
  await go(t,'/itinerary/'+itinerary);const [y,mo,dd]=next.split('-').map(Number);await see(t,new RegExp(`${dd}/${mo}/${String(y).slice(2)}`),'itinerary-after');
  await t.getByRole('link',{name:new RegExp('Xem phiếu xác nhận SR-'+id)}).click();await t.waitForURL(u=>u.searchParams.get('booking')===String(id));
  await shot(t,'slip-from-itinerary');step('mở phiếu từ lịch trình');
  await check(id,{Status:'Confirmed'});
 },
 // ---------------- Hotel ----------------
 H01:async()=>{ // + H04
  const {id}=await bookStay();const t=page('Hotel','traveler');await go(t,views.traveler(id));await see(t,/^Phiếu xác nhận dịch vụ$/,'slip');
  await arrive(id);await handover('Hotel',id);await returnAndSettle('Hotel',id);await check(id,{Status:'Completed',ActualAmount:800000,CommissionAmount:80000});
 },
 H03:async()=>{const {id}=await bookStay('Hotel',{policy:'Full'});await check(id,{Status:'Confirmed',AmountPaid:800000});await arrive(id);await handover('Hotel',id);await returnAndSettle('Hotel',id);await check(id,{Status:'Completed'})},
 H05:async()=>{
  const day=nextDay('Hotel');const t=page('Hotel','traveler');await command('PayAtVenue',fx.Hotel.service,day);
  const end=new Date(Date.parse(day)+86400000).toISOString().slice(0,10);await go(t,'/stays/'+fx.Hotel.poi);
  await t.fill('#stay-arrival',day);await t.fill('#stay-departure',end);await t.fill('#stay-contact-name','Mai UAT');await t.fill('#stay-contact','0905123456');
  const inquiry=(await must(t,'/stay-inquiries',()=>t.locator('button[type=submit]').last().click())).json().id;
  const pv=page('Hotel','provider');await go(pv,'/provider/stays?requestId='+inquiry);await pv.getByRole('button',{name:/Soạn báo giá/}).first().click();
  await pv.locator('#offer-room-'+inquiry).selectOption(String(fx.Hotel.service));await pv.locator('#offer-price-'+inquiry).fill('800000');
  await must(pv,'/offers',()=>pv.getByRole('button',{name:/Gửi báo giá/}).first().click());
  await command('offerage',inquiry);step('(thử nghiệm) báo giá quá 24 giờ; lifecycle: '+await command('lifecycle',0));
  await go(t,'/services/requests?tab=stays');await see(t,/hết hạn|Hết hạn/,'offer-expired');
 },
 H06:async()=>{try{await S.H06body()}finally{await command('rooms',fx.Hotel.service,'50')}},
 H06body:async()=>{ // + H07 (rooms counted per night)
  await command('rooms',fx.Hotel.service,'2');step('loại phòng có 2 phòng');
  const day=nextDay('Hotel');const mid=new Date(Date.parse(day)+86400000).toISOString().slice(0,10);
  const hold=await command('hold',fx.Hotel.service,at(mid,14).toISOString()+'|'+at(new Date(Date.parse(mid)+86400000).toISOString().slice(0,10),12).toISOString()+'|1');
  step('khách khác giữ 1 phòng đêm giữa SR-'+hold);
  await bookStay('Hotel',{arrival:day,nights:3,rooms:2,price:4800000,expectFail:true});
  // After the held night: both rooms are free again.
  const ok=await bookStay('Hotel',{arrival:new Date(Date.parse(mid)+86400000).toISOString().slice(0,10),nights:2,rooms:2,price:3200000});
  await check(ok.id,{Quantity:2,Status:'Confirmed'});await command('rooms',fx.Hotel.service,'50');
 },
 H08:async()=>{
  const {id,day}=await bookStay('Hotel',{nights:2});const later=new Date(Date.parse(day)+2*86400000).toISOString().slice(0,10);
  const r=await propose('Hotel','traveler',id,{start:later,end:new Date(Date.parse(later)+2*86400000).toISOString().slice(0,10),note:'Lùi 2 ngày'},true);assert(r.ok,r.body);
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);await check(id,{TotalPrice:800000});
  const t=page('Hotel','traveler');await go(t,views.traveler(id));await see(t,/Đã áp dụng/,'changed');
 },
 H09:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id);await handover('Hotel',id);
  const b=await command('check',id);const end=new Date(Date.parse(b.EndAtUtc)+7*3600000+86400000).toISOString().slice(0,10);
  const r=await propose('Hotel','traveler',id,{end,note:'Ở thêm 1 đêm'},true);assert(r.ok,r.body);
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);
  await check(id,{TotalPrice:800000,'Use.Added':400000});
  await returnAndSettle('Hotel',id);await check(id,{'Use.Stage':'Payment','Use.Due':400000});
  await act('Hotel','provider',id,'collect');await check(id,{Status:'Completed',ActualAmount:800000});
 },
 H10:async()=>{try{await S.H10body()}finally{await command('rooms',fx.Hotel.service,'50')}},
 H10body:async()=>{
  await command('rooms',fx.Hotel.service,'1');
  // A date well away from the other hotel scenarios: only this stay and the competing hold share the room.
  const {id,end}=await bookStay('Hotel',{nights:1,price:400000,arrival:new Date(Date.parse(nextDay('Hotel'))+20*86400000).toISOString().slice(0,10)});
  const after=new Date(Date.parse(end)+86400000).toISOString().slice(0,10);
  await command('hold',fx.Hotel.service,at(end,14).toISOString()+'|'+at(after,12).toISOString()+'|1');step('khách khác đã giữ đêm tiếp theo');
  const r=await propose('Hotel','traveler',id,{end:after,note:'Ở thêm 1 đêm'},true);assert(!r.ok);step('gia hạn bị từ chối '+r.status);
  await see(page('Hotel','traveler'),/không còn đủ chỗ/,'no-room');await check(id,{TotalPrice:400000});await command('rooms',fx.Hotel.service,'50');
 },
 H11:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id,'soon','90');
  await act('Hotel','provider',id,'start',{note:'Nhận phòng sớm 90 phút, phòng đã sẵn sàng'});await act('Hotel','traveler',id,'receive');
  await check(id,{'Use.Stage':'Active'});
 },
 H12:async()=>{ // + H19
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id);await handover('Hotel',id);
  await returnAndSettle('Hotel',id,{lines:[{name:'Trả phòng muộn 3 giờ',kind:'surcharge',quantity:1,unitPrice:150000},{name:'Minibar',kind:'item',quantity:2,unitPrice:25000}]});
  for(const r of ['traveler','provider']){const pg=page('Hotel',r);await go(pg,views[r](id));await see(pg,/Còn phải thanh toán/,'payment-'+r)}
  await act('Hotel','provider',id,'collect');await check(id,{Status:'Completed',ActualAmount:600000,CommissionAmount:40000});
 },
 H13:async()=>{
  const {id}=await bookStay('Hotel',{nights:2});await arrive(id);await handover('Hotel',id);
  await act('Hotel','provider',id,'finish',{note:'Khách trả phòng sớm 1 đêm, không phụ thu',lines:[{name:'Phụ thu',kind:'surcharge',quantity:1,unitPrice:0}]});
  await act('Hotel','traveler',id,'agree');await check(id,{Status:'Completed',ActualAmount:800000});
  step('chính sách: không tự hoàn đêm chưa ở; khách có đường phản ánh 7 ngày');
  await act('Hotel','traveler',id,'complain',{note:'Đề nghị xem xét hoàn 1 đêm chưa ở'});
  await act('Hotel','staff',id,'resolve',{note:'Theo điều kiện đã lưu khi đặt: không hoàn đêm chưa ở'});
 },
 H14:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,rooms:1,price:400000});
  const r=await propose('Hotel','traveler',id,{quantity:2,note:'Thêm 2 khách, cần thêm 1 phòng'},true);assert(r.ok,r.body);
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);await check(id,{Quantity:2,TotalPrice:800000});
 },
 H15:async()=>{
  const room=await command('addroom',fx.Hotel.service,'600000');step('loại phòng hướng biển #'+room);
  const {id}=await bookStay('Hotel',{nights:1,price:400000});
  const r=await propose('Hotel','traveler',id,{serviceId:room,note:'Nâng cấp phòng hướng biển'},true);assert(r.ok,r.body);
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);await check(id,{ServiceId:Number(room),TotalPrice:600000});
 },
 H16:async()=>{
  const {id}=await bookStay('Hotel',{policy:'Full',nights:1,price:400000});await arrive(id);
  await act('Hotel','traveler',id,'unserved',{note:'Lễ tân báo hết phòng dù đã xác nhận'});
  await act('Hotel','staff',id,'verify',{note:'Khách sạn xác nhận overbooking đêm nay'});
  await check(id,{Status:'Cancelled',CancelledBy:'Provider',RefundAmount:400000});
 },
 H17:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id);
  await act('Hotel','provider',id,'start',{note:'Phòng 205, giao phòng'});
  await act('Hotel','traveler',id,'dispute',{note:'Phòng không có cửa sổ như mô tả'});
  await act('Hotel','staff',id,'retry',{note:'Yêu cầu khách sạn đổi phòng đúng mô tả'});
  await act('Hotel','provider',id,'start',{note:'Đổi sang phòng 301 có cửa sổ'});await act('Hotel','traveler',id,'receive');await check(id,{'Use.Stage':'Active'});
 },
 H18:async()=>{
  const {id}=await bookStay('Hotel',{policy:'Full',nights:1,rooms:2,price:800000});
  const r=await propose('Hotel','traveler',id,{quantity:1,note:'Hủy bớt 1 phòng'},true);assert(r.ok,r.body);
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);
  await check(id,{Quantity:1,TotalPrice:400000,RefundAmount:400000,RefundStatus:'Pending'});await settleRefund('Hotel',id,400000);
 },
 H21:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id);await handover('Hotel',id);
  await act('Hotel','provider',id,'finish',{note:'Vỡ đèn ngủ, ảnh đính kèm số 12',lines:[{name:'Đèn ngủ',kind:'damage',quantity:1,unitPrice:300000}]});
  await act('Hotel','traveler',id,'dispute',{note:'Đèn đã hỏng từ khi nhận phòng'});
  await act('Hotel','staff',id,'assess',{note:'Biên bản nhận phòng không ghi tình trạng đèn',amount:0});
  await check(id,{Status:'Completed',ActualAmount:400000});
 },
 H22:async()=>{
  const {id}=await bookStay('Hotel',{policy:'Full',nights:1,price:400000});await arrive(id,'missed');
  await act('Hotel','provider',id,'noshow',{note:'Khách không đến nhận phòng'});
  await act('Hotel','traveler',id,'contest',{note:'Tôi đến 23:00, lễ tân báo hết phòng'});
  await act('Hotel','staff',id,'overturn',{note:'Khách sạn xác nhận đã bán phòng cho khách khác'});
  await check(id,{Status:'Cancelled',RefundAmount:400000});
 },
 H23:async()=>{ // + H24
  const {id}=await bookStay('Hotel',{policy:'Full',nights:1,price:400000});await cancelByProvider('Hotel',id,'Khách sạn bảo trì đột xuất');
  await check(id,{Status:'Cancelled',RefundAmount:400000});await settleRefund('Hotel',id,400000);await check(id,{RefundStatus:'Completed'});
 },
 H25:async()=>{
  const {id}=await bookStay('Hotel',{nights:1,price:400000});await arrive(id);await handover('Hotel',id);await returnAndSettle('Hotel',id);
  await act('Hotel','traveler',id,'complain',{note:'Phòng ồn, điều hòa kém'});await act('Hotel','staff',id,'resolve',{note:'Khách sạn xin lỗi và tặng voucher'});
 },
 H26:async()=>{
  // Two links: link A opened in one tab (not paid yet), expired; link B paid; then payOS reports A paid late.
  const {id}=await bookStay('Hotel',{policy:'Full',nights:1,price:400000,noPay:true});
  const t=page('Hotel','traveler');await go(t,views.traveler(id));
  await t.route('**/payments/mock-complete',route=>route.abort());
  await must(t,'/'+id+'/payments',()=>t.getByRole('button',{name:/Thanh toán ngay/}).first().click()).catch(()=>{});
  await t.unroute('**/payments/mock-complete');step('khách mở liên kết A (chưa trả)');
  await command('linkexpire',id);step('(thử nghiệm) liên kết A hết hạn');
  await pay('Hotel',id);await check(id,{Status:'Confirmed',AmountPaid:400000});
  step('callback liên kết A đến muộn: '+await command('callback',id,'first'));
  await go(t,views.traveler(id));await see(t,/Đối tác đang hoàn/,'duplicate');
  await check(id,{Status:'Confirmed',AmountPaid:800000,RefundAmount:400000,RefundStatus:'Pending'});
  step('callback A lặp lại: '+await command('callback',id,'first-replay'));await check(id,{AmountPaid:800000,RefundAmount:400000});
 },
 H27:async()=>{
  const itinerary=await command('itinerary',fx.Hotel.traveler);step('lịch trình #'+itinerary);
  const {id}=await bookStay('Hotel',{nights:1,price:400000,itinerary});
  const it=page('Hotel','traveler');await go(it,'/itinerary/'+itinerary);await see(it,/Dịch vụ đã xác nhận/,'itinerary');
  await it.getByRole('link',{name:new RegExp('Xem phiếu xác nhận SR-'+id)}).click();await it.waitForURL(u=>u.searchParams.get('booking')===String(id));
  await shot(it,'slip-from-itinerary');step('mở phiếu từ lịch trình');
  const t=page('Hotel','traveler');await go(t,'/services/requests?tab=stays');
  await t.getByRole('button',{name:'Thông báo',exact:true}).first().click();
  const msg=t.locator('li button[aria-label]').filter({hasText:new RegExp('SR-'+id)}).first();await msg.waitFor({timeout:20000});await msg.click();
  await t.waitForURL(u=>u.searchParams.get('booking')===String(id));await shot(t,'bell');step('thông báo mở đúng SR-'+id);
 },
 H28:async()=>{const {id}=await bookStay('Hotel',{nights:1,price:400000});await intruders('Hotel',id)},
 // ---------------- Vehicle ----------------
 V01:async()=>{ // + V03, V11
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);const collected=await handover('Vehicle',id);step('thu khi giao '+fmt(collected));
  await returnAndSettle('Vehicle',id);await act('Vehicle','provider',id,'repay',{note:'SEC-'+id,amount:500000});await act('Vehicle','traveler',id,'received');
  await check(id,{Status:'Completed',ActualAmount:200000,CommissionAmount:20000});
 },
 V02:async()=>{const id=await bookSlot('Vehicle',{policy:'Full',quantity:1});await check(id,{Status:'Confirmed',AmountPaid:200000})},
 V04:async()=>{const id=await bookSlot('Vehicle',{quantity:2});await check(id,{Quantity:2,'Use.Security':1000000,TotalPrice:400000})},
 V05:async()=>{
  const day=nextDay('Vehicle');for(const k of [0,1,2])await command('PayAtVenue',fx.Vehicle.service,new Date(Date.parse(day)+k*86400000).toISOString().slice(0,10));
  days.Vehicle+=2;const ret=local(at(new Date(Date.parse(day)+2*86400000).toISOString().slice(0,10),12));
  const id=await bookSlot('Vehicle',{quantity:1,day,returnLocal:ret});await check(id,{TotalPrice:400000});
 },
 V06:async()=>{ // + V07
  const id=await bookSlot('Vehicle',{quantity:1});await act('Vehicle','traveler',id,'request',{note:'Khách sạn Biển Xanh, 12 Võ Nguyên Giáp'});
  await act('Vehicle','provider',id,'deliver');await check(id,{'Use.Stage':'Ready','Use.Delivery':'Khách sạn Biển Xanh, 12 Võ Nguyên Giáp'});
  const id2=await bookSlot('Vehicle',{quantity:1});await act('Vehicle','traveler',id2,'request',{note:'Sân bay Đà Nẵng'});
  await act('Vehicle','provider',id2,'decline',{note:'Ngoài vùng giao xe'});await check(id2,{'Use.Delivery':null});
 },
 V08:async()=>{
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await act('Vehicle','provider',id,'start',{note:'59-UAT 999, 800 km'});
  await act('Vehicle','traveler',id,'dispute',{note:'Xe giao khác loại đã đặt, không phải Vision'});
  await act('Vehicle','staff',id,'retry',{note:'Yêu cầu đối tác giao đúng loại xe'});await check(id,{'Use.Stage':'Correct'});
 },
 V09:async()=>{
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await handover('Vehicle',id);
  const b=await command('check',id);const r=await propose('Vehicle','traveler',id,{end:local(new Date(Date.parse(b.EndAtUtc)+13*3600000)),note:'Gia hạn sang ngày thứ hai'});
  assert(r.ok,r.body);const d=await decide('Vehicle','provider',id,'accept');assert(d.ok,d.body);
  await check(id,{Status:'Confirmed',TotalPrice:400000,'Use.Added':200000});
 },
 V10:async()=>{
  const id=await bookSlot('Vehicle',{quantity:2});await arrive(id);await handover('Vehicle',id);
  const b=await command('check',id);
  await command('hold',fx.Vehicle.service,new Date(Date.parse(b.EndAtUtc)+3600000).toISOString()+'|'+new Date(Date.parse(b.EndAtUtc)+86400000).toISOString()+'|1');
  step('khách khác giữ 1 xe từ 1 giờ sau khi trả');
  const r=await propose('Vehicle','traveler',id,{end:local(new Date(Date.parse(b.EndAtUtc)+5*3600000)),note:'Gia hạn 5 giờ'});
  assert(!r.ok);step('gia hạn trùng lịch bị từ chối '+r.status);await see(page('Vehicle','traveler'),/không còn đủ chỗ/,'clash');await check(id,{TotalPrice:400000});
 },
 V12:async()=>{
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await handover('Vehicle',id);await arrive(id,'ended','2');
  await act('Vehicle','provider',id,'finish',{note:'Trả trễ 2 giờ, phí trễ theo bảng giá niêm yết',amount:100000});
  await act('Vehicle','traveler',id,'agree');await act('Vehicle','provider',id,'repay',{note:'SEC-'+id,amount:400000});await act('Vehicle','traveler',id,'received');
  await check(id,{Status:'Completed','Use.Deduction':100000});
 },
 V13:async()=>{
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await handover('Vehicle',id);
  await act('Vehicle','provider',id,'finish',{note:'Khách trả xe sớm 20 giờ',amount:0});await act('Vehicle','traveler',id,'agree');
  await act('Vehicle','provider',id,'repay',{note:'SEC-'+id,amount:500000});await act('Vehicle','traveler',id,'received');
  await check(id,{Status:'Completed',ActualAmount:200000});step('chính sách: không tự hoàn thời gian chưa dùng; khách có đường phản ánh');
 },
 V14:async()=>{ // + V15, V20
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await handover('Vehicle',id);
  await act('Vehicle','provider',id,'finish',{note:'Trầy gương trái, ảnh đối chiếu số 001',amount:200000});
  await act('Vehicle','traveler',id,'dispute',{note:'Gương đã trầy từ khi nhận xe'});
  await act('Vehicle','staff',id,'assess',{note:'Biên bản giao xe không ghi gương, chia đôi',amount:100000});
  await act('Vehicle','provider',id,'repay',{note:'SEC-'+id,amount:400000});await act('Vehicle','traveler',id,'received');
  await check(id,{Status:'Completed','Use.Deduction':100000});
 },
 V16:async()=>{ // + V17
  const id=await bookSlot('Vehicle',{quantity:1});await arrive(id);await handover('Vehicle',id);await returnAndSettle('Vehicle',id);
  await act('Vehicle','provider',id,'repay',{note:'SEC-'+id+'-1',amount:500000});
  await act('Vehicle','traveler',id,'dispute',{note:'Chưa nhận lại tiền bảo đảm'});
  await act('Vehicle','staff',id,'retry',{note:'Giao dịch thất bại theo sao kê'});
  await act('Vehicle','provider',id,'repay',{note:'SEC-'+id+'-2',amount:500000});await act('Vehicle','traveler',id,'received');await check(id,{Status:'Completed'});
 },
 V18:async()=>{const id=await bookSlot('Vehicle',{policy:'Full',quantity:1});await cancelByTraveler('Vehicle',id);
  await check(id,{Status:'Cancelled',RefundAmount:200000});await settleRefund('Vehicle',id,200000)},
 V19:async()=>{const id=await bookSlot('Vehicle',{policy:'Full',quantity:1});await cancelByProvider('Vehicle',id,'Xe hỏng đột xuất, không thể bàn giao');
  await check(id,{Status:'Cancelled',CancelledBy:'Provider',RefundAmount:200000})},
 V21:async()=>{
  const id=await bookSlot('Vehicle',{quantity:1});const t=page('Vehicle','traveler');await go(t,'/services/requests?tab=Vehicle');
  await t.getByRole('button',{name:'Thông báo',exact:true}).first().click();
  const msg=t.locator('li button[aria-label]').filter({hasText:new RegExp('SR-'+id)}).first();await msg.waitFor({timeout:20000});await msg.click();
  await t.waitForURL(u=>u.searchParams.get('booking')===String(id));await shot(t,'bell');step('thông báo mở đúng SR-'+id);
 },
 V22:async()=>{const id=await bookSlot('Vehicle',{quantity:1});await intruders('Vehicle',id)},
 // Overdue record: reminded once, then sent to Staff (X10).
 X10:async()=>{
  const id=await bookSlot('Restaurant',{quantity:2});await arrive(id);await act('Restaurant','provider',id,'seat',{note:'2 khách, bàn 5'});
  await arrive(id,'ended','30');step('lifecycle: '+await command('lifecycle',0));await check(id,{'Use.Issue':null});
  const t=page('Restaurant','traveler');await go(t,views.traveler(id));await see(t,/Nhắc hoàn tất biên bản/,'reminded');
  await command('stale',id);step('lifecycle: '+await command('lifecycle',0));await check(id,{'Use.Issue':'Overdue',NeedsReview:true,Status:'Confirmed'});
  const s=P['all:staff'];await go(s,views.staff());await see(s,/Biên bản quá hạn/,'staff-overdue');
  await act('Restaurant','staff',id,'retry',{note:'Đã gọi hai bên, yêu cầu hoàn tất hóa đơn'});
 },
 Y01:async()=>{ // H14: change guests without changing rooms, dates or the quoted rate.
  const {id}=await bookStay('Hotel',{guests:1,nights:1,rooms:1,price:400000});
  const initial=await check(id,{'Use.Guests':1,Quantity:1,TotalPrice:400000});
  const r=await propose('Hotel','traveler',id,{guests:2,note:'Thêm một khách cùng phòng'},true);assert(r.ok,r.body);
  await check(id,{'Use.Guests':1,'Use.Changes.0.Guests':2,'Use.Changes.0.Status':'Pending'});
  const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);
  await check(id,{'Use.Guests':2,Quantity:1,TotalPrice:400000,StartAtUtc:initial.StartAtUtc,EndAtUtc:initial.EndAtUtc,
   'Use.Changes.0.Due':0,'Use.Changes.0.Refund':0});
  const t=page('Hotel','traveler');await go(t,views.traveler(id));
  await t.locator(`[data-changes="${id}"]`).getByText(/2 khách/).first().waitFor();await shot(t,'guest-count');
 },
 Y02:async()=>{ // Rejected and withdrawn requests do not alter a prepaid booking.
  const {id}=await bookStay('Hotel',{policy:'Full',guests:2,nights:1,price:400000});
  for(const [role,decision] of [['traveler','reject'],['provider','withdraw']]){
   const p=await propose('Hotel','provider',id,{guests:1,note:'Điều chỉnh số khách, giữ nguyên phòng'},true);assert(p.ok,p.body);
   const d=await decide('Hotel',role,id,decision);assert(d.ok,d.body);
   await check(id,{Status:'Confirmed','Use.Guests':2,Quantity:1,TotalPrice:400000,AmountPaid:400000,RefundAmount:0});
  }
 },
 Y03:async()=>{ // H20: security is per room, separate from prepayment. Inside grace there is no late fee.
  const id=await securedStay({rooms:2,policy:'Full'});
  await checkLate('Hotel',id,5,0,0,600000);
  await act('Hotel','traveler',id,'agree');await repaySecurity('Hotel',id,600000);
  await check(id,{ActualAmount:800000,AmountPaid:800000,CommissionAmount:80000,RefundAmount:0});
 },
 Y04:async()=>{ // 85 min - 15 min = two started hours. A failed repayment must remain open until retry.
  const id=await securedStay();
  await checkLate('Hotel',id,85,50000,100000,300000);
  await act('Hotel','traveler',id,'agree');await repaySecurity('Hotel',id,150000,true);
  await check(id,{ActualAmount:550000,CommissionAmount:40000,'Use.Deduction':150000});
 },
 Y05:async()=>{ // Above security, collect only the difference. Staff reduces the disputed amount.
  const id=await securedStay();
  await checkLate('Hotel',id,310,300000,150000,300000);
  await act('Hotel','traveler',id,'dispute',{note:'Đề nghị kiểm tra lại chi phí kính'});
  await act('Hotel','staff',id,'assess',{note:'Đối chiếu chứng từ, chốt tổng ngoài giá phòng 400.000',amount:400000});
  await check(id,{Status:'Confirmed','Use.Stage':'Payment','Use.Bill':400000,'Use.Deduction':300000,'Use.Due':100000});
  await act('Hotel','provider',id,'collect');
  await check(id,{Status:'Completed',ActualAmount:800000,CommissionAmount:40000,'Use.Due':0});
 },
 Y06:async()=>{ // Vehicle cap and a staff reduction after a dispute.
  const id=await withTerms('Vehicle',()=>bookSlot('Vehicle',{quantity:1}));
  await arrive(id);await handover('Vehicle',id);await checkLate('Vehicle',id,310,0,150000,500000);
  await act('Vehicle','traveler',id,'dispute',{note:'Đã trả xe sớm hơn lúc lập biên bản'});
  await act('Vehicle','staff',id,'assess',{note:'Đã xác minh giờ trả theo ảnh và nhật ký, tính 2 giờ',amount:100000});
  await check(id,{'Use.Deduction':100000});
  await repaySecurity('Vehicle',id,400000);
  await check(id,{ActualAmount:300000,CommissionAmount:20000});
 },
 Y07:async()=>{ // Room count and security change only after the second party approves.
  await withTerms('Hotel',async()=>{
   const {id}=await bookStay('Hotel',{rooms:1,guests:2,nights:1,price:400000});
   const r=await propose('Hotel','traveler',id,{quantity:2,note:'Bổ sung một phòng'},true);assert(r.ok,r.body);
   await check(id,{'Use.Security':300000,Quantity:1});
   const d=await decide('Hotel','provider',id,'accept');assert(d.ok,d.body);
   await check(id,{'Use.Security':600000,'Use.Guests':2,Quantity:2,TotalPrice:800000});
  });
 },
 Y08:async()=>{ // Late fee and manual damage share the deposit, not the commission base.
  const id=await withTerms('Vehicle',()=>bookSlot('Vehicle',{quantity:1}));
  await arrive(id);await handover('Vehicle',id);await checkLate('Vehicle',id,85,50000,100000,500000);
  await act('Vehicle','traveler',id,'agree');await repaySecurity('Vehicle',id,350000);
  await check(id,{ActualAmount:300000,CommissionAmount:20000});
 },
 Y09:async()=>{ // A new security policy after viewing a quote requires renewed consent.
  try{await bookStay('Hotel',{changeTerms:true,expectFail:true,nights:1,price:400000})}
  finally{assert.equal(await command('terms',fx.Hotel.service,'restore'),'restored')}
 },
 Y10:async()=>{ // Provider sets terms in the UI. Read them back after a hard reload.
  const pv=page('Hotel','provider');
  const open=async()=>{
   await go(pv,'/provider/services');
   await pv.locator('section[aria-labelledby=hotel-rooms-title] button[aria-label]').first().click({timeout:15000});
   await pv.getByRole('button',{name:/Lưu loại phòng|Save room/}).waitFor({timeout:5000});
  };
  await open();
  const fields=[['Không thu bảo đảm','350000'],['Không tính phí','60000'],['0','20'],['Không giới hạn','190000']];
  const form=pv.locator('form').filter({has:pv.locator('#hotel-room-name')});
  const count=form.locator('#hotel-room-count');
  if(!Number(await count.inputValue()))await count.fill('5');
  for(const [key,v] of fields)await form.getByPlaceholder(key,{exact:true}).fill(v);
  await form.locator('button[type=submit]').click();
  await form.locator('[role=status],[role=alert]').first().waitFor({timeout:15000});
  assert.equal(await form.locator('[role=alert]').count(),0,await form.locator('[role=alert]').first().textContent({timeout:300}).catch(()=>''));
  await pv.reload();await open();
  for(const [key,v] of fields)assert.equal(await form.getByPlaceholder(key,{exact:true}).inputValue(),v);
  step('cấu hình bảo đảm, phí, miễn, trần lưu sau tải lại');await shot(pv,'hotel-terms');
 },
};

async function run(){
 const want=process.argv.slice(2);const codes=Object.keys(S).filter(c=>want.includes('all')||want.includes(c)||want.includes(c[0]));
 const cats=[...new Set(codes.flatMap(c=>c[0]==='Y'?['H','V']:c[0]==='X'?'R':c[0]))];
 const browser=await dep('playwright').chromium.launch({executablePath:process.env.UAT_BROWSER});
 try{
  ctx={code:'login',steps:[],evidence:[],bookings:new Set(),days:[]};
  for(const k of cats){const c=CAT[k];
   for(const r of ['traveler','provider','providerB'])P[c+':'+r]=await login(browser,c,r,log);
   P[c+':other']=await login(browser,c==='Vehicle'?'Hotel':'Vehicle','traveler',log);
   if(c==='Restaurant'){P[c+':provider2']=await login(browser,c,'provider',log);}
  }
  P['all:staff']=await login(browser,'Vehicle','staff',log);P['all:staff2']=await login(browser,'Vehicle','staff2',log);
  P['all:staff']._email='staff-refunds@example.test';P['all:staff2']._email='staff-refunds-2@example.test';
  for(const k of cats){P[CAT[k]+':staff']=P['all:staff']}
  for(const code of codes.filter(c=>!c.endsWith('body'))){
   ctx={code,steps:[],evidence:[],bookings:new Set(),days:[]};const started=Date.now();
   try{await S[code]();results[code]={status:'PASS',steps:ctx.steps,evidence:ctx.evidence,bookings:[...ctx.bookings],ms:Date.now()-started};log('PASS',code)}
   catch(e){
    const pg=Object.values(P).find(p=>p.url&&!p.isClosed())||null;
    results[code]={status:'FAIL',error:e.message.slice(0,600),steps:ctx.steps,evidence:ctx.evidence,bookings:[...ctx.bookings]};
    log('FAIL',code,e.message.slice(0,400));
    for(const [name,p] of Object.entries(P))if(code.startsWith('Y')||name.includes(CAT[code[0]]||'Restaurant'))await p.screenshot({path:dir+`/uat2-${code}-error-${name.replace(':','-')}.png`}).catch(()=>{});
   }
   fs.writeFileSync(resultsFile,JSON.stringify(results,null,1));
   // The traveler calendar lists 14 dates: close this scenario's days (test data only; its bookings stay).
   for(const [cat,day] of ctx.days){await command('closeday',fx[cat].service,day).catch(()=>{});
    for(const k of [1,2])await command('closeday',fx[cat].service,new Date(Date.parse(day)+k*86400000).toISOString().slice(0,10)).catch(()=>{})}
  }
 }finally{await browser.close()}
}
run().catch(e=>{console.error(e);process.exit(1)});
