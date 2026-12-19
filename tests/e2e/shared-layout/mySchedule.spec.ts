import { textContrast } from './textContrast';
import { expect, test, type Page } from '@playwright/test';
import { writeFile } from 'node:fs/promises';
import { planningIngress, seedPlanning } from './planningIngress';
import { loadSharedLayoutConfig } from './sharedLayoutConfig';

/** Create distinct owned Trips without mutating the shared Trip used by the viewer regression. */
async function createPlan(page: Page, name: string, local: string) {
    await page.goto('/User/Trip/Create');
    await page.getByLabel('Name', { exact: true }).fill(name);
    await page.locator('button[value="save-edit"]').click();
    await page.waitForURL('**/User/Trip/Edit/*');
    const trip = new URL(page.url()).pathname.split('/').pop()!;
    await planningIngress(page.context(), trip);
    await expect(page.locator('.trip-editor-workspace')).toBeVisible();
    const entries = [{ id: crypto.randomUUID(), label: 'Harbour walk', allocationMinutes: 90,
        when: { form: 'at', value: { precision: 'dateTime', local } } }];
    expect(await seedPlanning(page, { trip, target: { type: 'trip', id: trip }, parentId: trip,
        value: { format: 1, entries } })).toBe(200);
}

/** Record the real styled surface, including the private viewer in its own tab. */
async function capture(page: Page, folder: string, name: string) {
    await page.screenshot({ path: `${folder}/my-${name}.png` });
    const data = await page.locator('#schedule').evaluate(root => ({
        route: location.pathname, language: document.documentElement.lang, theme: document.body.dataset.bsTheme,
        width: innerWidth, height: innerHeight, display: getComputedStyle(root).display,
        overflow: root.scrollWidth - root.clientWidth, background: getComputedStyle(root).backgroundColor,
        columns: getComputedStyle(root.querySelector('.sc-month,.sc-grid,.sc-agenda,[data-result]')!).gridTemplateColumns
    }));
    await writeFile(`${folder}/my-${name}.json`, JSON.stringify(data));
    expect(data.overflow).toBe(0);
    expect(data.display).toBe('flex');
}

/** Activate today's Week card from another day, then change dates while the owner check waits. */
async function openWeekCard(page: Page, day: string, folder: string) {
    const root = page.locator('#schedule');
    const week = root.locator('[data-view=week]');
    const complete = () => expect(root.locator('[data-progress]')).toHaveText('Complete');
    await complete();
    const others = await root.locator('[data-day][aria-pressed=false]').evaluateAll(nodes =>
        nodes.map(node => node.getAttribute('data-day')));
    await root.locator(`[data-day="${others[0]}"]`).click();
    await week.click();
    await complete();
    await root.locator('.sc-alternative summary').click();
    const card = root.locator('.sc-alternative [data-object]').first();
    const key = await card.getAttribute('data-object');
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    await page.route('**/editor/planning/schedule', async route => {
        await gate;
        await route.continue();
    }, { times: 1 });
    const popup = page.waitForEvent('popup');
    await card.focus();
    await card.press('Enter');
    const viewer = await popup;
    await root.locator(`[data-day="${others[1]}"]`).click();
    release();
    await expect(viewer.locator('#schedule [aria-current=true]')).toHaveAttribute('data-object', key!);
    await expect(viewer.locator(`#schedule [data-day="${day}"]`)).toHaveAttribute('aria-pressed', 'true');
    await capture(viewer, folder, 'week-destination');
    await viewer.locator('[data-return]').click();
    await root.locator('[data-today]').click();
    await complete();
}

test('private My Schedule combines Trips and returns to a selected match', async ({ page, context }, info) => {
    // Includes two protected creations and fresh viewer documents before the locale reload.
    test.setTimeout(60000);
    const { username, password } = loadSharedLayoutConfig();
    const folder = process.env.WAYFARER_SCHEDULE_SCREENSHOTS ?? info.outputDir;
    await context.route('**/api/trip-lifecycle/web/trip-create/**', route => route.fallback({
        headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '6' }
    }));
    await page.setViewportSize({ width: 1366, height: 900 });
    await page.goto('/Identity/Account/Login');
    await page.getByLabel('Username').fill(username);
    await page.getByLabel('Password').fill(password);
    await Promise.all([page.waitForURL(url => !url.pathname.endsWith('/Account/Login')),
        page.getByRole('button', { name: 'Log in' }).click()]);
    const day = await page.evaluate(() => new Date().toLocaleDateString('sv-SE'));
    await createPlan(page, 'Crete', day + 'T09:00');
    await createPlan(page, 'Cyclades', day + 'T09:15');
    await page.goto('/User/Trip');
    await page.locator('.nav-user-btn').click();
    let release!: () => void;
    const gate = new Promise<void>(resolve => { release = resolve; });
    await page.route('**/api/trips/planning/schedule', async route => {
        await gate;
        await route.continue();
    }, { times: 1 });
    await page.getByRole('link', { name: 'My Schedule', exact: true }).click();
    const root = page.locator('#schedule');
    await expect(root.locator('[data-progress]')).toContainText('partial');
    await capture(page, folder, 'loading');
    release();
    const complete = () => expect(root.locator('[data-progress]')).toHaveText('Complete');
    await complete();
    await expect(root.locator('.sc-agenda button')).toHaveCount(2);
    await expect(root.locator('.sc-agenda')).toBeVisible();
    await capture(page, folder, 'day');
    await root.locator('[data-view=month]').click();
    await expect(root.locator(`[data-day="${day}"] b`)).toHaveText('2');
    await root.locator('[data-view=week]').click();
    await expect(root.locator('.sc-block')).toHaveCount(2);
    await root.locator('.sc-block').first().scrollIntoViewIfNeeded();
    await capture(page, folder, 'week');
    await openWeekCard(page, day, folder);
    await root.locator('[data-trips]').click();
    for (const name of ['Crete', 'Cyclades']) {
        await root.locator('[data-list] label').filter({ hasText: name }).locator('input').check();
        await complete();
        await expect(root.locator('.sc-agenda button')).toHaveCount(name === 'Crete' ? 1 : 2);
    }
    await capture(page, folder, 'filters');
    await root.locator('[data-trips]').click();
    await root.locator('[data-query]').fill('Harbour');
    await complete();
    await expect(root.locator('[data-result]')).toHaveCount(2);
    await capture(page, folder, 'search');
    for (const name of ['Crete', 'Cyclades']) {
        const match = root.locator('[data-result]').filter({ hasText: name });
        await match.click();
        const selected = root.locator('[aria-current=true]');
        const popup = page.waitForEvent('popup');
        await selected.click();
        const viewer = await popup;
        await expect(viewer.locator('#schedule [aria-current=true]')).toContainText('Harbour');
        await capture(viewer, folder, 'viewer-' + name);
        await viewer.locator('[data-return]').click();
        await expect(selected).toBeFocused();
        await root.locator('[data-back]').click();
        await expect(match).toBeFocused();
        await expect(root.locator('[data-query]')).toHaveValue('Harbour');
    }
    await capture(page, folder, 'return');
    await page.getByRole('button', { name: 'Language', exact: true }).click();
    await page.locator('#language-dialog input[value="el-GR"]').check();
    await page.getByRole('button', { name: 'Apply', exact: true }).click();
    await expect(page.locator('html')).toHaveAttribute('lang', 'el-GR');
    if (await page.locator('body').getAttribute('data-bs-theme') !== 'dark') await page.locator('#themeToggle').click();
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(root.locator('.sc-agenda button')).toHaveCount(2);
    const ratios = [];
    for (const selector of ['[data-today]', '[data-trips]', '[data-jump]', '[data-filters]']) {
        const ratio = await textContrast(root.locator(selector));
        ratios.push([selector, ratio]);
        expect(ratio).toBeGreaterThanOrEqual(4.5);
    }
    await writeFile(`${folder}/my-contrast.json`, JSON.stringify(ratios));
    await capture(page, folder, 'phone');
});
