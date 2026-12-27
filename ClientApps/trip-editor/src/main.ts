import { guardRecovery } from '../../../wwwroot/js/Areas/User/Trip/recoveryAccess.js';
import { message as localize } from '../../../wwwroot/js/localization/messages.js';
import { createApp, ref } from 'vue';
import { enableWorkspaceLanguage } from '../../../wwwroot/js/localization/languageNavigation.js';
import type { BootstrapConfig } from './types';
import { metadataAccount, metadataWorkspaceError } from './recovery/recoverMetadata';
import './theme.css';
import './map.css';
import './styles.css';
import './mobileDrawer.css';
import './surfaces.css';
import './iconSelector.css';
import './richNotes.css';
import './visitProgress.css';

const mountElement = document.getElementById('trip-editor-app');
const compositionElement = document.getElementById('trip-composition-app');
/** Failed chunk loading leaves a normal recovery link and never retries a construction/mutation. */
const loadFailed = (element: HTMLElement): void => {
  const message = document.createElement('p'); message.setAttribute('role', 'alert');
  message.textContent = localize('Editor.LoadFailed', 'The Trip workspace could not load. Refresh this page or return to My Trips.');
  const link = document.createElement('a'); link.href = '/User/Trip'; link.textContent = localize('Editor.MyTrips', 'My Trips');
  element.replaceChildren(message, link);
};

// The selected Vue workspace owns its graph, map and unsaved controls throughout the visit.
let resumeEditor: ((current: () => boolean) => Promise<boolean>) | undefined;

/** Keep mounted form input while independently qualifying private material after a page return. */
function mountWorkspace(): void {
  if (compositionElement) {
    // The same entry/theme and shared editors serve the selected comparison layout.
    const token = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input')?.value ?? '';
    const account = compositionElement.dataset.accountId ?? '';
    if (compositionElement.dataset.copy) {
      void import('./composition/CopyToTrip.vue').then(({ default: CopyToTrip }) => createApp(CopyToTrip,
        { account, token, source: compositionElement.dataset.source ?? '', destination: compositionElement.dataset.destination ?? '' }).mount(compositionElement))
        .then(enableWorkspaceLanguage)
        .catch(() => { loadFailed(compositionElement); enableWorkspaceLanguage(); });
    } else {
      void import('./composition/CompositionApp.vue').then(({ default: CompositionApp }) => createApp(CompositionApp,
        { account, compositionId: compositionElement.dataset.compositionId ?? '', token }).mount(compositionElement))
        .then(enableWorkspaceLanguage)
        .catch(() => { loadFailed(compositionElement); enableWorkspaceLanguage(); });
    }
  } else if (!mountElement) {
    throw new Error('Trip Editor mount element was not found.');
  } else {

    const tokenInput = document.querySelector<HTMLInputElement>('#trip-editor-antiforgery input[name="__RequestVerificationToken"]');
    const config: BootstrapConfig = {
      tripId: mountElement.dataset.tripId ?? '',
      tripName: mountElement.dataset.tripName ?? '',
      editorEndpoint: mountElement.dataset.editorEndpoint ?? '',
      tripIndexUrl: mountElement.dataset.tripIndexUrl ?? '/User/Trip/Index',
      tilesUrl: mountElement.dataset.tilesUrl ?? '/Public/tiles/{z}/{x}/{y}.png',
      antiforgeryToken: tokenInput?.value ?? ''
    };

    // Load only the selected workspace. Shared Vue/Leaflet/editor code remains a common Vite chunk.
    void import('./App.vue').then(({ default: App }) => {
      const editor = createApp(App, { config }).provide(metadataAccount, mountElement.dataset.accountId ?? '')
        .provide(metadataWorkspaceError, ref(null)).mount(mountElement) as InstanceType<typeof App>;
      resumeEditor = editor.resume;
    }).catch(() => loadFailed(mountElement));
  }
}

const workspace = compositionElement ?? mountElement;
if (workspace) {
  const account = workspace.dataset.accountId;
  const trip = workspace.dataset.tripId;
  let started = false;
  const fallback = document.createElement('p');
  fallback.setAttribute('role', 'status');
  workspace.after(fallback);
  guardRecovery(workspace, account, () => {
    fallback.replaceChildren();
    if (!started) mountWorkspace();
    else if (compositionElement) window.dispatchEvent(new Event('trip-recovery-resume'));
    started = true;
  }, () => window.dispatchEvent(new Event('trip-recovery-withdraw')), async current => {
    const active = () => current() && workspace.dataset.accountId === account && workspace.dataset.tripId === trip;
    if (!active()) return false;
    if (!started || compositionElement) return true;
    return !!resumeEditor && resumeEditor(active);
  }, () => {
    const link = document.createElement('a');
    link.href = new URL('User/Trip', new URL(document.documentElement.dataset.applicationRoot ?? '/', location.origin)).href;
    link.textContent = localize('Editor.MyTrips', 'My Trips');
    fallback.replaceChildren(localize('Editor.ReceiptOwnerUnavailable', 'Current Trip values are unavailable. Your draft and save history are retained.'), ' ', link);
  });
}
