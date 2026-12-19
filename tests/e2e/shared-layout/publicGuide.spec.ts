import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { planningIngress, seedArea, seedPlanning } from './planningIngress';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';
import { textContrast } from './textContrast';

/** Retain rendered measurements beside each guide capture. */
async function capture(page: Page, folder: string, name: string) {
    const root = page.locator('#trip-guide');
    const layout = await root.evaluate(element => ({
        route: location.pathname, language: document.documentElement.lang, theme: document.body.dataset.bsTheme,
        width: innerWidth, height: innerHeight, display: getComputedStyle(element).display,
        overflow: element.scrollWidth - element.clientWidth, background: getComputedStyle(element).backgroundColor
    }));
    const contrast = await textContrast(root.locator('strong').first());
    const day = root.locator('nav button').first();
    if (await day.count()) await expect.poll(() => textContrast(day)).toBeGreaterThanOrEqual(4.5);
    const dayContrast = await day.count() ? await textContrast(day) : null;
    await page.screenshot({ path: `${folder}/${name}.png` });
    await writeFile(`${folder}/${name}.json`, JSON.stringify({ ...layout, contrast, dayContrast }));
    expect(layout.overflow).toBe(0);
    expect(contrast).toBeGreaterThanOrEqual(4.5);
}

/** Include two indistinguishable names and a journey crossing back one local day. */
async function seedGuide(page: Page, trip: string, region: string, place: string) {
    expect(await seedArea(page, trip, region)).toBe(200);
    const graph = await (await page.request.get(`/api/trips/${trip}/editor`)).json();
    const area = graph.areaOrderByRegionId[region][0];
    const entries = ['2027-03', '2027-08'].map(local => ({ id: crypto.randomUUID(),
        when: { form: 'at', value: { precision: 'month', local } } }));
    expect(await seedPlanning(page, { trip, target: { type: 'area', id: area }, parentId: region,
        value: { format: 1, entries } })).toBe(200);
    const entry = (local: string) => ({ id: crypto.randomUUID(), label: 'PRIVATE',
        when: { form: 'at', value: { precision: 'dateTime', local } } });
    expect(await seedPlanning(page, { trip, target: { type: 'place', id: place }, parentId: region,
        value: { format: 1, entries: [entry('2027-06-10T10:00')] } })).toBe(200);
    expect(await seedPlanning(page, { trip, target: { type: 'trip', id: trip }, parentId: trip,
        value: { format: 1, entries: [entry('2027-06-12T17:00'), {
            id: crypto.randomUUID(), kind: 'travel', when: { form: 'period',
                start: { state: 'known', value: { precision: 'dateTime', local: '2027-06-11T00:30', zone: 'Asia/Tokyo' } },
                end: { state: 'known', value: { precision: 'dateTime', local: '2027-06-10T18:30', zone: 'America/Los_Angeles' } }
            } }] } })).toBe(200);
}

/** One mounted journey with independent cookies and a real private editor save. */
test('selective public guide', async ({ page, context, browser }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const folder = process.env.WAYFARER_SCHEDULE_SCREENSHOTS ?? info.outputDir;
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const path = `/User/Trip/View/${trip}`;
    const url = `/Public/Trips/${trip}`;
    await planningIngress(context, trip);
    await page.setViewportSize({ width: 1366, height: 900 });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(u => !u.pathname.endsWith('/Account/Login')),
        page.getByRole('button', { name: 'Log in' }).click()]);
    await page.goto(`/User/Trip/Edit/${trip}`);
    await expect(page.locator('.trip-editor-workspace')).toBeVisible();
    const graph = await (await page.request.get(`/api/trips/${trip}/editor`)).json();
    const region = graph.regionOrder[0];
    const place = graph.placeOrderByRegionId[region][0];
    await seedGuide(page, trip, region, place);
    const guide = page.locator('#trip-guide');
    const publish = async () => {
        await guide.getByText('Preview all').click();
        await expect(guide).toContainText('Departure Day 2 00:30 · Arrival Day 1 18:30');
        await guide.getByText('Confirm publication').click();
        await expect(guide).toBeHidden();
        await expect(page.locator('#hide-guide')).toBeVisible();
    };
    await page.goto(path);
    await page.locator('#review-guide').click();
    await guide.locator('select').first().selectOption('times');
    await expect(guide.locator('article')).toHaveCount(5);
    const search = guide.locator('input[type=search]');
    const august = guide.locator('article').filter({ hasText: 'August 2027' });
    const march = guide.locator('article').filter({ hasText: 'March 2027' });
    await search.fill('August 2027');
    await expect(guide.locator('article:visible')).toHaveCount(1);
    await august.locator('select').selectOption('include');
    await capture(page, folder, 'august');
    await search.clear();
    await expect(march.locator('select')).toHaveValue('omit');
    for (const card of await guide.locator('article').filter({ hasNotText: 'Garden' }).all()) {
        await card.locator('select').selectOption('include');
        for (const clock of await card.locator('input').all()) await clock.check();
    }
    await capture(page, folder, 'review');
    // Drop the reply after the host commits, then observe receipt lookup without another dispatch.
    let writes = 0;
    await page.route('**/editor/guide', async route => {
        if (route.request().method() !== 'PATCH') return route.fallback();
        writes++;
        if (writes !== 1) return route.fallback();
        const response = await route.fetch();
        expect(response.status()).toBe(200);
        await route.abort();
    });
    const recovery = page.waitForResponse(r => r.url().includes('/guide/operations/') && r.status() === 200);
    await publish();
    await recovery;
    expect(writes).toBe(1);
    const reader = await browser.newPage({ baseURL: new URL(page.url()).origin, viewport: { width: 1366, height: 900 } });
    await reader.goto(url);
    expect(await reader.content()).not.toContain('PRIVATE');
    await reader.locator('#open-guide').click();
    const publicGuide = reader.locator('#trip-guide');
    await expect(publicGuide).toContainText('17:00');
    await expect(publicGuide).not.toContainText('PRIVATE');
    await expect(publicGuide).toContainText('Departure Day 2 00:30 · Arrival Day 1 18:30');
    await expect(publicGuide.getByText('Garden')).toHaveCount(1);
    const bytes = await (await reader.request.get(url + '/schedule')).text();
    expect(bytes).not.toMatch(/2027|August|March|Tokyo|Los_Angeles/);
    await writeFile(folder + '/anonymous.json', bytes);
    await capture(reader, folder, 'reader');
    await publicGuide.locator('input').fill('Browser place');
    await publicGuide.locator('.guide-card').click();
    await expect(publicGuide).toBeHidden();
    await page.goto(`/User/Trip/Edit/${trip}`);
    const planning = page.locator('[data-planning]');
    await planning.locator('summary').first().click();
    await planning.locator('input[type=time]').first().fill('18:00');
    await planning.getByRole('button', { name: 'Save planning', exact: true }).click();
    await expect(planning.getByRole('status')).toHaveText('Planning saved.');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await expect(page.getByText(/Private differences/).first()).toBeVisible();
    expect(await (await reader.request.get(url + '/schedule')).text()).toContain('17:00');
    await page.goto(path);
    await page.locator('#review-guide').click();
    await expect(august.locator('select')).toHaveValue('retain');
    await expect(march.locator('select')).toHaveValue('omit');
    const ferry = guide.locator('article').filter({ hasText: '18:00' });
    await ferry.locator('select').selectOption('include');
    await ferry.locator('input').check();
    await publish();
    await reader.goto(url);
    await reader.getByRole('button', { name: 'Language', exact: true }).click();
    await reader.locator('#language-dialog input[value="el-GR"]').check();
    await reader.getByRole('button', { name: 'Apply', exact: true }).click();
    await expect(reader.locator('html')).toHaveAttribute('lang', 'el-GR');
    await reader.setViewportSize({ width: 390, height: 844 });
    await reader.locator('#open-guide').click();
    await expect(publicGuide).toContainText('18:00');
    await publicGuide.locator('[data-theme]').click();
    await capture(reader, folder, 'phone');
    // Interrupt Hide after issuance. Reload and manual review must retain the proof without replay.
    let interrupted = false;
    await page.route('**/editor/guide', route => {
        if (interrupted || route.request().method() !== 'PATCH') return route.fallback();
        interrupted = true;
        return route.abort();
    });
    const observe = () => page.waitForResponse(r => r.url().includes('/guide/operations/') && r.status() === 200);
    const attempt = observe();
    await page.locator('#hide-guide').click();
    expect((await (await attempt).json()).state).toBe('unobserved');
    await page.reload();
    await expect(page.locator('#guide-status')).toContainText('could not be confirmed');
    await expect(page.locator('#hide-guide')).toBeVisible();
    await page.locator('#review-guide').click();
    await expect(guide).toContainText('could not be confirmed');
    await expect(guide.locator('article')).toHaveCount(5);
    await capture(page, folder, 'interrupted');
    expect(writes).toBe(2);
    expect((await reader.request.get(url + '/schedule')).status()).toBe(200);
    await page.keyboard.press('Escape');
    await page.locator('#hide-guide').click();
    await expect(page.locator('#hide-guide')).toBeHidden();
    expect((await reader.request.get(url + '/schedule')).status()).toBe(404);
    expect(writes).toBe(3);
    await reader.close();
});
