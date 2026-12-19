import { textContrast } from './textContrast';
import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { planningIngress, seedPlanning } from './planningIngress';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Seed only the supervisor-owned graph via the protected writer. */
const savePlans = async (page: Page, trip: string) => {
    await page.goto(`/User/Trip/Edit/${trip}`);
    await expect(page.locator('.trip-editor-workspace')).toBeVisible();
    const graph = await (await page.request.get(`/api/trips/${trip}/editor`)).json();
    const region = graph.regionOrder[0];
    const place = graph.placeOrderByRegionId[region][0];
    const bound = (local: string) => ({ state: 'known', value: { precision: 'date', local } });
    const flightClock = (time: string, zone: string) => ({
        state: 'known', value: { precision: 'dateTime', local: '2027-08-01T' + time, zone }
    });
    const timed = (label: string, local: string, allocationMinutes?: number) => ({
        id: crypto.randomUUID(), label, allocationMinutes, when: { form: 'at', value: { precision: 'dateTime', local } }
    });
    const save = (type: string, id: string, parentId: string, entries: unknown[]) =>
        seedPlanning(page, { trip, target: { type, id }, parentId, value: { format: 1, entries } });
    expect(await save('trip', trip, trip, [{ id: crypto.randomUUID(), label: 'Crete',
        when: { form: 'at', value: { precision: 'month', local: '2027-08' } } },
        { id: crypto.randomUUID(), kind: 'travel', label: 'Flight', when: { form: 'period',
            start: flightClock('11:15', 'Europe/London'), end: flightClock('15:00', 'Europe/Athens') } }
    ])).toBe(200);
    expect(await save('region', region, trip, [{ id: crypto.randomUUID(), kind: 'stay',
        when: { form: 'period', start: bound('2027-08-01'), end: bound('2027-08-06') } }])).toBe(200);
    expect(await save('place', place, region, [
        timed('Knossos · Main entrance', '2027-08-01T09:00', 120), timed('Κνωσός · Ξενάγηση', '2027-08-01T09:15', 75),
        timed('Lunch', '2027-08-01T13:00'), timed('Ferry', '2027-08-01T23:30', 90),
        timed('Knossos · Gardens', '2027-08-05T10:15'), { id: crypto.randomUUID(), label: 'Museum', when: { form: 'flexible' } }
    ])).toBe(200);
};

/** Read the mounted map's camera, marker position, selection and legend without changing viewer state. */
test('private Trip Schedule returns to Map and Read', async ({ page, context }, info) => {
    const { username, password } = loadSharedLayoutConfig();
    const trip = process.env.WAYFARER_E2E_TRIP_ID!;
    const path = `/User/Trip/View/${trip}`;
    const folder = process.env.WAYFARER_SCHEDULE_SCREENSHOTS ?? info.outputDir;
    const schedule = page.locator('#schedule');
    const capture = async (name: string) => {
        await page.screenshot({ path: `${folder}/${name}.png` });
        const layout = await schedule.evaluate(element => ({
            route: location.pathname, language: document.documentElement.lang, theme: document.body.dataset.bsTheme,
            width: innerWidth, height: innerHeight, display: getComputedStyle(element).display,
            overflow: element.scrollWidth - element.clientWidth,
            columns: getComputedStyle(element.querySelector('.sc-month,.sc-grid,.sc-agenda,[data-result]')!).gridTemplateColumns,
            background: getComputedStyle(element).backgroundColor
        }));
        await writeFile(`${folder}/${name}.json`, JSON.stringify(layout));
        expect(layout.overflow).toBe(0);
        expect(layout.display).toBe('flex');
    };
    await planningIngress(context, trip);
    await page.setViewportSize({ width: 1366, height: 900 });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
        page.getByRole('button', { name: 'Log in' }).click()]);
    await savePlans(page, trip);
    await page.goto(`/Public/Trips/${trip}`);
    await expect(page.locator('#btn-expand-readable')).toBeAttached();
    await expect(schedule).toHaveCount(0);
    await page.goto(path);
    await page.locator('#mapContainer .leaflet-control-zoom-in').click();
    await expect(page).toHaveURL(/zoom=13/);
    const map = () => page.evaluate(() => ({
        camera: location.search, marker: document.querySelector<HTMLElement>('.leaflet-marker-icon')?.style.transform,
        selection: document.querySelector('#trip-view')?.getAttribute('data-active-segment-id'),
        scroll: document.querySelector('#sidebar-primary')?.scrollTop
    }));
    const before = await map();
    expect(before.marker).toBeTruthy();
    const open = page.locator('#open-schedule');
    await open.click();
    await expect(schedule.locator('.sc-month')).toBeVisible();
    await capture('month');
    await schedule.locator('[data-view=week]').click();
    await expect(schedule.locator('.sc-block[data-on="2027-08-01"]')).toHaveCount(6);
    const arrival = schedule.locator('.sc-point').filter({ hasText: '15:00 Arrival Europe/Athens' });
    await expect(arrival).toHaveCSS('top', '900px');
    await expect(schedule.locator('.sc-point').filter({ hasText: '11:15 Departure Europe/London' })).toHaveCSS('top', '675px');
    await expect(schedule.locator('.sc-block').first()).toBeInViewport();
    await capture('week');
    await schedule.locator('.sc-week').evaluate(grid => grid.scrollTop = 0);
    await capture('midnight');
    await arrival.click();
    await expect(schedule.locator('[aria-current=true]')).toContainText('Flight');
    await capture('arrival');
    await expect(schedule.locator('[data-marker]').first()).toHaveJSProperty('complete', true);
    expect(await schedule.locator('[data-marker]').first().evaluate((el: HTMLImageElement) => el.naturalWidth)).toBeGreaterThan(0);
    await capture('day');
    await schedule.locator('[data-query]').fill('ΚΝΩΣΟΣ');
    await schedule.locator('[data-filters]').click();
    await schedule.locator('[data-type]').selectOption('place');
    await schedule.locator('[data-period]').fill('2027-08-01');
    await capture('search');
    await schedule.locator('[data-filters]').click();
    await schedule.locator('[data-result]').click();
    const current = schedule.locator('[aria-current=true]');
    await expect(current).toContainText('Ξενάγηση');
    await schedule.locator('[data-theme]').click();
    await expect(page.locator('body')).toHaveAttribute('data-bs-theme', 'dark');
    await capture('dark-selection');
    await schedule.locator('[data-back]').click();
    await expect(schedule.locator('[data-result]')).toBeFocused();
    await schedule.locator('[data-clear]').click();
    await page.keyboard.press('Escape');
    await expect(open).toBeFocused();
    expect(await map()).toEqual(before);
    await page.locator('#btn-expand-readable').click();
    await expect(page.locator('#readableViewModal .itinerary-place-label')).toHaveText('1-Browser place');
    await expect(page.locator('#readableViewModal')).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(page.locator('#readableViewModal')).toBeHidden();
    // Supplement the real snapshot once with the hidden Region shape covered by the routed database test.
    await page.route('**/editor/planning/schedule', async route => {
        const response = await route.fetch({ headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '5' } });
        const snapshot = await response.json();
        snapshot.targets.push({ type: 'region', id: crypto.randomUUID(), shadow: true, viewerMissing: true,
            entries: [ { entry: { id: crypto.randomUUID(), label: 'Retained plan',
                when: { form: 'at', value: { precision: 'date', local: '2027-08-01' } } } } ] });
        await route.fulfill({ response, json: snapshot });
    }, { times: 1 });
    await open.click();
    await schedule.locator('[data-query]').fill('Retained plan');
    await schedule.locator('[data-result]').click();
    await expect(current).toContainText('No sidebar link');
    await expect(current).toBeFocused();
    await expect(current).toHaveJSProperty('tagName', 'ARTICLE');
    await capture('retained');
    await schedule.locator('.sc-agenda button[data-object]').filter({ hasText: 'Browser region' }).first().click();
    await expect(schedule).toBeHidden();
    await expect(page.locator('#sidebar-primary .accordion-item:focus')).toContainText('Browser region');
    await page.getByRole('button', { name: 'Language', exact: true }).click();
    await page.locator('#language-dialog input[value="el-GR"]').check();
    await page.getByRole('button', { name: 'Apply', exact: true }).click();
    await expect(page.locator('html')).toHaveAttribute('lang', 'el-GR');
    await page.waitForLoadState('load');
    await page.setViewportSize({ width: 390, height: 844 });
    await open.click();
    await expect(schedule.locator('.sc-month')).toBeVisible();
    const ratios = [];
    for (const selector of ['[data-jump]', '[data-step="1"]', '[data-view=week]', '[data-day="2027-08-01"]']) {
        const control = schedule.locator(selector);
        await expect.poll(() => textContrast(control)).toBeGreaterThanOrEqual(4.5);
        ratios.push([selector, await textContrast(control)]);
    }
    await writeFile(`${folder}/contrast.json`, JSON.stringify(ratios));
    await capture('phone-month');
    await schedule.locator('[data-jump]').click();
    const input = schedule.locator('[data-date] input');
    await input.fill('2027-08-02');
    await capture('phone-jump');
    await input.press('Enter');
    await expect(schedule.locator('.sc-agenda')).toContainText('01:00');
    await schedule.locator('details summary').first().click();
    await schedule.locator('details summary').last().click();
    await schedule.locator('details').last().scrollIntoViewIfNeeded();
    await capture('phone-context');
    await schedule.locator('[data-theme]').click();
    await capture('phone-light');
    await schedule.locator('[data-close]').click();
    await open.click();
    await expect(schedule.locator('.sc-agenda')).toContainText('01:00');
});
