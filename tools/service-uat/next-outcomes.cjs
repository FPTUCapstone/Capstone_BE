const assert = require('node:assert/strict');
const fs = require('node:fs');
const { randomUUID } = require('node:crypto');
const { login, origin, dir, command, dep } = require('./next-login.cjs');

async function run() {
  const { upcoming, ongoing, returned, handover } = JSON.parse(fs.readFileSync(dir + '/outcomes.json'));
  const browser = await dep('playwright').chromium.launch({ executablePath: process.env.UAT_BROWSER });
  let page;
  try {
    page = await login(browser, 'Vehicle', 'provider', console.log);
    const complete = page.getByRole('button', { name: /Đánh dấu Hoàn thành dịch vụ/ });
    const absent = page.getByRole('button', { name: /Đánh dấu Khách vắng mặt/ });
    const amount = page.locator('#w104-actual-amount');
    const shot = name => page.screenshot({ path: dir + '/' + name + '.png', fullPage: true });
    const go = route => page.goto(origin + '/provider/bookings' + route, { waitUntil: 'domcontentloaded', timeout: 120000 });
    const api = id => origin + '/api/provider/service-booking-requests/' + id;
    const read = async id => {
      const response = await page.request.get(api(id));
      assert.equal(response.status(), 200);
      return (await response.json()).data;
    };
    const list = async () => {
      await go('');
      for (const id of [upcoming, ongoing, handover, returned]) {
        const link = page.locator('a[href="/provider/bookings/' + id + '"]:visible').first();
        await link.waitFor();
        assert.equal((await link.innerText()).includes('Ghi nhận KQ'), id === returned);
      }
    };
    await list();
    await shot('01-list');
    await page.setViewportSize({ width: 390, height: 844 });
    await list();
    await shot('02-mobile');
    await page.setViewportSize({ width: 1360, height: 900 });
    console.log('PASS only returned legacy booking ready on desktop and mobile');

    await go('/' + upcoming);
    await page.getByText('Chưa mở ghi nhận kết quả').first().waitFor();
    assert.equal(await complete.count() + await absent.count() + await amount.count(), 0);
    await shot('03-upcoming');
    for (const id of [ongoing, handover]) {
      await go('/' + id);
      await absent.waitFor();
      assert.equal(await complete.count() + await amount.count(), 0);
      const booking = await read(id);
      const result = await page.request.post(api(id) + '/outcome', {
        headers: { Origin: origin, 'Idempotency-Key': randomUUID() },
        data: { outcome: 'Completed', actualAmount: 600000, rowVersion: booking.rowVersion },
      });
      assert.ok([400, 409, 422].includes(result.status()), 'unexpected response ' + result.status());
      assert.equal((await command('check', id)).Status, 'Confirmed');
      await shot(id === ongoing ? '04-ongoing' : '05-handover');
      console.log('PASS blocked completion', id, result.status());
    }

    async function submit(id, label) {
      const [response] = await Promise.all([
        page.waitForResponse(r => r.url() === api(id) + '/outcome' && r.request().method() === 'POST'),
        page.getByRole('button', { name: label, exact: true }).click(),
      ]);
      assert.ok(response.ok(), (await response.text()).slice(0, 300));
      await response.finished();
      return command('check', id);
    }
    await go('/' + returned);
    await amount.fill('600000');
    await complete.click();
    const done = await submit(returned, 'Xác nhận hoàn thành');
    assert.equal(done.Status, 'Completed');
    assert.equal(done.ActualAmount, 600000);
    assert.equal((await read(returned)).commissionAmount, 60000);
    await go('/' + returned);
    await page.getByText('SR-' + returned, { exact: false }).first().waitFor();
    assert.equal(await complete.count() + await absent.count(), 0);
    await shot('06-completed');
    console.log('PASS completed once, actual 600000, commission 60000');
    await go('/' + ongoing);
    await absent.click();
    const noShow = await submit(ongoing, 'Xác nhận vắng mặt');
    assert.equal(noShow.Status, 'NoShow');
    assert.equal((await read(ongoing)).commissionAmount, 0);
    await absent.waitFor({ state: 'hidden' });
    await shot('07-absent');
    console.log('PASS no-show before scheduled return, commission 0');
  } catch (error) {
    if (page) {
      console.log((await page.locator('body').innerText()).slice(-1000));
      await page.screenshot({ path: dir + '/error.png' }).catch(() => {});
    }
    throw error;
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
