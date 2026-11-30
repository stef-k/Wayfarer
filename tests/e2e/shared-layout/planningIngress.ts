import type { BrowserContext } from '@playwright/test';

/** Drives the authenticated app lane behind the managed harness's trusted fixture peer. */
export async function planningIngress(context: BrowserContext, tripId: string): Promise<void> {
  await context.route('**/.well-known/wayfarer-trip-dispatch', route => route.fulfill({
    status: 200, headers: { 'Cache-Control': 'no-store', 'Content-Type': 'text/plain' },
    body: 'wayfarer-trip-dispatch-5-planning'
  }));
  await context.route(url => url.pathname.startsWith(`/api/trips/${tripId}/editor`), route => route.fallback({
    headers: { ...route.request().headers(), 'x-wayfarer-verified-trip-ingress': '5' }
  }));
}
