import { guardRecovery } from '../../../../wwwroot/js/Areas/User/Trip/recoveryAccess.js';
import { createApp } from 'vue';
import MyTripsRecovery from './MyTripsRecovery.vue';

// The authenticated My Trips page can load custody without loading the map or editor graph.
const root = document.getElementById('trip-metadata-recovery');
if (root?.dataset.accountId && root.dataset.editorUrl) {
  const { accountId: account, editorUrl } = root.dataset;
  let app: ReturnType<typeof createApp> | undefined;
  guardRecovery(root, account, () => {
    app = createApp(MyTripsRecovery, { account, editorUrl });
    app.mount(root);
  }, () => { app?.unmount(); app = undefined; });
}
