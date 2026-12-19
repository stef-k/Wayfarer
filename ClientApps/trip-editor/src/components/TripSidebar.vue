<script setup lang="ts">
import { regionDisplayName } from '../regionDisplayName.js';
import { message as localize } from '../../../../wwwroot/js/localization/messages.js';
import { computed, inject, ref, watch } from 'vue';
import type { EditorArea, EditorGeocodeSearchResult, EditorMutationResult, EditorPlace, EditorRegion, EditorSegment, EditorTripState, Guid } from '../types';
import type { EditorSurfaceController } from '../composables/useEditorSurface';
import { planningWorkspaceKey } from '../planning/planningState';
import { discardBeforeSwitchingTabs } from './editorNavigationText';
import PlanCheck from '../planning/PlanCheck.vue';
import MetadataEditor from './MetadataEditor.vue';
import StructureRecoveryPanel from '../recovery/StructureRecoveryPanel.vue';
import PlanningRecoveryPanel from '../recovery/PlanningRecoveryPanel.vue';
import MapSearchControl from './MapSearchControl.vue';
import RegionManager from './RegionManager.vue';
import SegmentManager from './SegmentManager.vue';
import VisitProgressSurface from './VisitProgressSurface.vue';
import type { TripEditorMapView, AreaPolygonWorkOptions, PlaceDraftMarkerPreview, SegmentDraftRoutePreview } from '../map/leafletAdapter';
import type { EditorSegmentDraftPresentation, SegmentPresentationKey } from '../segments/editorSegmentPresentation';
import type { PlaceCoordinatePicker } from './placeCoordinateMapWork';
import type { SegmentRouteEditor } from './segmentRouteMapWork';

type SidebarSearchResult = {
  hasMatches: boolean;
  regions: EditorRegion[];
  placesByRegionId: Record<Guid, Guid[]>;
  areasByRegionId: Record<Guid, Guid[]>;
};

const props = defineProps<{
  state: EditorTripState;
  /** Pass user viewport notifications to the persistent metadata draft owner. */
  capturedMapView?: TripEditorMapView | null;
  editorSurface: EditorSurfaceController;
  editorEndpoint: string;
  antiforgeryToken: string;
  tripIndexUrl: string;
  hiddenSegmentIds: ReadonlySet<Guid>;
  selectedPlaceId: Guid | null;
  activeSegmentKey: SegmentPresentationKey | null;
  pendingSearchAdd: { result: EditorGeocodeSearchResult; regionId: Guid; requestId: number } | null;
  mobileDrawerActive?: boolean;
  isMapWorkActive?: boolean;
  completedSearchAddRequestId?: number | null;
  coordinatePicker: PlaceCoordinatePicker;
  polygonEditor: { startAreaPolygonWork: (options: AreaPolygonWorkOptions) => () => void };
  routeEditor: SegmentRouteEditor;
  selectPlace: (placeId: Guid) => Promise<boolean>;
  selectSegment: (key: SegmentPresentationKey) => Promise<boolean>;
  clearSelectedPlace: () => Promise<boolean>;
}>();

const emit = defineEmits<{
  mutationApplied: [result: EditorMutationResult<unknown>];
  hiddenSegmentIdsChanged: [ids: Set<Guid>];
  placeDraftPreviewChanged: [preview: PlaceDraftMarkerPreview | null];
  segmentRouteDraftPreviewChanged: [preview: SegmentDraftRoutePreview | null];
  activeSegmentDraftChanged: [snapshot: EditorSegmentDraftPresentation | null];
  activeSegmentCleared: [key: SegmentPresentationKey];
  searchAddOpened: [requestId: number];
  searchAddPlace: [request: { result: EditorGeocodeSearchResult; regionId: Guid; requestId: number }];
  searchClearPreview: [];
  searchPreview: [result: EditorGeocodeSearchResult];
}>();

type MobileDrawerTab = 'trip' | 'regions' | 'segments';
type MobileDrawerState = 'collapsed' | 'peek' | 'expanded-view' | 'expanded-edit';

const searchQuery = ref('');
const regionDraftDirty = ref(false);
const segmentDraftDirty = ref(false);
const isVisitProgressOpen = ref(false);
const activeMobileTab = ref<MobileDrawerTab>('trip');
const mobileDrawerState = ref<Exclude<MobileDrawerState, 'expanded-edit'>>('peek');
const normalizedSearchQuery = computed(() => normalize(searchQuery.value));
const searchMinimumCharacters = computed(() => props.state.options.limits?.sidebarSearchMinCharacters ?? 1);
const isSearchActive = computed(() => normalizedSearchQuery.value.length >= searchMinimumCharacters.value);
const orderedSegments = computed(() => props.state.segmentOrder.map(id => props.state.segmentsById[id]).filter(Boolean) as EditorSegment[]);
const filteredSegments = computed(() => (isSearchActive.value ? orderedSegments.value.filter(segment => matchesSegment(props.state, segment, normalizedSearchQuery.value)) : orderedSegments.value));
const sidebarSearch = computed<SidebarSearchResult>(() => {
  if (!isSearchActive.value) {
    return {
      hasMatches: true,
      regions: orderedVisibleRegions(props.state),
      placesByRegionId: props.state.placeOrderByRegionId,
      areasByRegionId: props.state.areaOrderByRegionId
    };
  }

  const result: SidebarSearchResult = {
    hasMatches: false,
    regions: [],
    placesByRegionId: {},
    areasByRegionId: {}
  };

  for (const region of orderedVisibleRegions(props.state)) {
    const regionMatches = includesSearch(regionDisplayName(region), normalizedSearchQuery.value);
    const places = orderedPlaces(props.state, region.id);
    const areas = orderedAreas(props.state, region.id);
    const matchingPlaces = regionMatches ? places : places.filter(place => matchesPlace(place, normalizedSearchQuery.value));
    const matchingAreas = regionMatches ? areas : areas.filter(area => includesSearch(area.name, normalizedSearchQuery.value));

    if (!regionMatches && matchingPlaces.length === 0 && matchingAreas.length === 0) {
      continue;
    }

    result.hasMatches = true;
    result.regions.push(region);
    result.placesByRegionId[region.id] = matchingPlaces.map(place => place.id);
    result.areasByRegionId[region.id] = matchingAreas.map(area => area.id);
  }

  return result;
});
const hasSidebarSearchMatches = computed(() => sidebarSearch.value.hasMatches || filteredSegments.value.length > 0);
// Combine child-owned flags without feeding the parent's aggregate back into either editor.
// Shared navigation accounts for independently saved Planning across all five target editors.
// Only saved graph changes refresh the quiet guide status. A review opens separately from this draft.
const guide = ref<{ mode: string; pending: boolean }>();
watch(() => [props.state.metadata.isPublic, props.state.metadata.planning,
  ...[props.state.regionsById, props.state.placesById, props.state.areasById, props.state.segmentsById]
    .flatMap(collection => Object.values(collection).map(row => row.planning))], async (_, __, cleanup) => {
  if (!props.state.metadata.isPublic) {
    guide.value = undefined;
    return;
  }
  const controller = new AbortController();
  cleanup(() => controller.abort());
  try {
    const response = await fetch(`/api/trips/${props.state.tripId}/editor/guide?statusOnly=true`,
      { signal: controller.signal, cache: 'no-store' });
    const data = response.ok ? await response.json() : undefined;
    if (!controller.signal.aborted) guide.value = data;
  } catch {
    if (!controller.signal.aborted) guide.value = undefined;
  }
}, { immediate: true });

const planningWorkspace = inject(planningWorkspaceKey, null);
const hasAnyDraftChanges = computed(() => regionDraftDirty.value || segmentDraftDirty.value || Boolean(planningWorkspace?.hasChanges.value));
/// Resolves the visible phone drawer height while preserving the active shared editor.
const drawerMode = computed<MobileDrawerState>(() => {
  if (props.editorSurface.isMapWorkActive.value) {
    return 'peek';
  }

  if (props.editorSurface.activeTarget.value && mobileDrawerState.value === 'expanded-view') {
    return 'expanded-edit';
  }

  return mobileDrawerState.value;
});

watch(
  () => props.editorSurface.activeTarget.value?.identity,
  () => {
    const target = props.editorSurface.activeTarget.value;
    if (!target) {
      return;
    }

    activeMobileTab.value = tabForTargetKind(target.kind);
    if (props.mobileDrawerActive) {
      mobileDrawerState.value = 'expanded-view';
    }
  }
);

watch(
  () => props.mobileDrawerActive,
  isActive => {
    if (!isActive) {
      return;
    }

    const target = props.editorSurface.activeTarget.value;
    if (target) {
      activeMobileTab.value = tabForTargetKind(target.kind);
      if (target.kind === 'metadata' && !props.editorSurface.isActiveTargetDirty()) {
        props.editorSurface.clearActiveTarget(target);
        mobileDrawerState.value = 'peek';
        return;
      }

      if (target.kind === 'metadata') {
        mobileDrawerState.value = 'expanded-view';
      }
      return;
    }

    if (props.selectedPlaceId) {
      activeMobileTab.value = 'regions';
    }
  }
);

watch(
  () => props.selectedPlaceId,
  placeId => {
    if (props.mobileDrawerActive && placeId) {
      void setMobileTab('regions');
    }
  }
);

/** Keeps the current tab and editor open if the user declines to discard the draft. */
async function setMobileTab(tab: MobileDrawerTab): Promise<void> {
  if (activeMobileTab.value === tab) {
    return;
  }

  const activeTarget = props.editorSurface.activeTarget.value;
  if (props.mobileDrawerActive && activeTarget && tabForTargetKind(activeTarget.kind) !== tab) {
    const canSwitch = await props.editorSurface.closeActiveTarget(discardBeforeSwitchingTabs(activeTarget.kind));
    if (!canSwitch) {
      activeMobileTab.value = tabForTargetKind(activeTarget.kind);
      return;
    }
  }

  activeMobileTab.value = tab;
}

function setMobileDrawerState(state: Exclude<MobileDrawerState, 'expanded-edit'>): void {
  if (props.editorSurface.isMapWorkActive.value) {
    return;
  }

  mobileDrawerState.value = state;
}

function tabForTargetKind(kind: string): MobileDrawerTab {
  if (kind === 'segment') {
    return 'segments';
  }

  if (kind === 'region' || kind === 'place' || kind === 'area') {
    return 'regions';
  }

  return 'trip';
}

const segmentLabel = (state: EditorTripState, segment: EditorSegment): string => {
  const from = segment.fromPlaceId ? state.placesById[segment.fromPlaceId]?.name : null;
  const to = segment.toPlaceId ? state.placesById[segment.toPlaceId]?.name : null;
  return segment.title || [from, to].filter(Boolean).join(' to ') || segment.mode || 'Segment';
};

const transportModeLabel = (state: EditorTripState, mode: string): string | null =>
  state.options.transportModes.find(option => option.value === mode)?.label ?? null;

const segmentModeText = (state: EditorTripState, segment: EditorSegment): string =>
  (transportModeLabel(state, segment.mode) ?? segment.mode) || 'mode unset';

function orderedVisibleRegions(state: EditorTripState): EditorRegion[] {
  return state.regionOrder.map(id => state.regionsById[id]).filter(region => region && (!region.isShadow || hasRegionChildren(state, region))) as EditorRegion[];
}

function orderedPlaces(state: EditorTripState, regionId: Guid): EditorPlace[] {
  return (state.placeOrderByRegionId[regionId] ?? []).map(id => state.placesById[id]).filter(Boolean) as EditorPlace[];
}

function orderedAreas(state: EditorTripState, regionId: Guid): EditorArea[] {
  return (state.areaOrderByRegionId[regionId] ?? []).map(id => state.areasById[id]).filter(Boolean) as EditorArea[];
}

function hasRegionChildren(state: EditorTripState, region: EditorRegion): boolean {
  return orderedPlaces(state, region.id).length > 0 || orderedAreas(state, region.id).length > 0;
}

function matchesPlace(place: EditorPlace, query: string): boolean {
  return includesSearch(place.name, query) || includesSearch(place.address, query);
}

function matchesSegment(state: EditorTripState, segment: EditorSegment, query: string): boolean {
  const from = segment.fromPlaceId ? state.placesById[segment.fromPlaceId]?.name : null;
  const to = segment.toPlaceId ? state.placesById[segment.toPlaceId]?.name : null;
  return [segmentLabel(state, segment), segment.mode, transportModeLabel(state, segment.mode), from, to].some(value => includesSearch(value, query));
}

function includesSearch(value: string | null | undefined, query: string): boolean {
  return normalize(value ?? '').includes(query);
}

function normalize(value: string): string {
  return value.trim().toLocaleLowerCase();
}
</script>

<template>
  <aside class="trip-editor-sidebar" :class="{ 'trip-editor-sidebar--mobile-drawer': mobileDrawerActive }" :data-mobile-drawer-state="drawerMode">
    <StructureRecoveryPanel v-if="state.ownerId" :account="state.ownerId" :trip-id="state.tripId" :endpoint="editorEndpoint" />
    <PlanningRecoveryPanel v-if="state.ownerId" :account="state.ownerId" :trip-id="state.tripId" :endpoint="editorEndpoint" />
    <header class="trip-editor-sidebar__header">
      <div>
        <p class="trip-editor-sidebar__eyebrow">{{ localize("Editor.Title", "Trip Editor") }}</p>
        <h1>{{ state.metadata.name }}</h1>
      </div>
      <a v-if="guide && guide.mode !== 'hidden'" :href="`/User/Trip/View/${state.tripId}#review-guide`" target="_blank" rel="noopener">
        {{ localize('Viewer.Schedulereview', 'Review & sync') }}
        <small v-if="guide.pending"> · {{ localize('Viewer.Schedulepending', 'Private differences') }}</small>
      </a>
      <span class="trip-editor-sidebar__status">{{ state.metadata.isPublic ? localize('Editor.TripPublic', 'Public') : localize('Editor.TripPrivate', 'Private') }}</span>
    </header>

    <template v-if="!mobileDrawerActive">
      <section class="trip-editor-panel trip-editor-sidebar-search">
        <label class="trip-editor-field">
          <span>{{ localize("Editor.SidebarSearch", "Sidebar search") }}</span>
          <input v-model="searchQuery" type="search" autocomplete="off" :placeholder="localize('Editor.SearchTripEntities', 'Search regions, places, areas, segments')" />
        </label>
        <p v-if="isSearchActive && !hasSidebarSearchMatches" class="trip-editor-empty-state">{{ localize("Editor.NoMatchingRegionsPlacesAreasOrSegments", "No matching regions, places, areas, or segments.") }}</p>
      </section>

    </template>

    <div class="trip-editor-mobile-drawer" :aria-label="localize('Editor.TripEditorMobileDrawer', 'Trip editor mobile drawer')">
      <div v-if="!editorSurface.isMapWorkActive.value" class="trip-editor-mobile-drawer__state-controls" :aria-label="localize('Editor.DrawerSize', 'Drawer size')">
        <button type="button" :aria-pressed="drawerMode === 'collapsed'" @click="setMobileDrawerState('collapsed')">{{ localize("Editor.Collapse", "Collapse") }}</button>
        <button type="button" :aria-pressed="drawerMode === 'peek'" @click="setMobileDrawerState('peek')">{{ localize("Editor.Peek", "Peek") }}</button>
        <button type="button" :aria-pressed="drawerMode === 'expanded-view' || drawerMode === 'expanded-edit'" @click="setMobileDrawerState('expanded-view')">{{ localize("Editor.Expand", "Expand") }}</button>
      </div>

      <nav class="trip-editor-mobile-drawer__tabs" :aria-label="localize('Editor.TripEditorSections', 'Trip editor sections')">
        <button type="button" :class="{ active: activeMobileTab === 'trip' }" :aria-pressed="activeMobileTab === 'trip'" @click="setMobileTab('trip')">{{ localize("Editor.Trip", "Trip") }}</button>
        <button type="button" :class="{ active: activeMobileTab === 'regions' }" :aria-pressed="activeMobileTab === 'regions'" @click="setMobileTab('regions')">{{ localize("Editor.Regions", "Regions") }}</button>
        <button type="button" :class="{ active: activeMobileTab === 'segments' }" :aria-pressed="activeMobileTab === 'segments'" @click="setMobileTab('segments')">{{ localize("Editor.Segments", "Segments") }}</button>
      </nav>

      <div class="trip-editor-mobile-drawer__body">
        <PlanCheck :state="state" :endpoint="editorEndpoint" :antiforgery="antiforgeryToken" :ordinary-dirty="regionDraftDirty || segmentDraftDirty" :surface="editorSurface" />
        <section v-show="!mobileDrawerActive || activeMobileTab === 'trip'" class="trip-editor-mobile-drawer__tab trip-editor-mobile-drawer__tab--trip" :aria-label="localize('Editor.TripTab', 'Trip tab')" :aria-hidden="mobileDrawerActive && activeMobileTab !== 'trip'" :inert="mobileDrawerActive && activeMobileTab !== 'trip'">
          <MetadataEditor
            :metadata="state.metadata"
            :captured-map-view="capturedMapView"
            :tags-by-slug="state.tagsBySlug"
            :tag-order="state.tagOrder"
            :tag-options="state.options.tag"
            :editor-surface="editorSurface"
            :editor-endpoint="editorEndpoint"
            :antiforgery-token="antiforgeryToken"
            :trip-index-url="tripIndexUrl"
            :has-region-draft-changes="hasAnyDraftChanges"
            :auto-open="!mobileDrawerActive"
            @mutation-applied="result => emit('mutationApplied', result)"
          />

          <section v-if="state.permissions.canReadVisitProgress" class="trip-editor-panel">
            <div class="trip-editor-panel__line">
              <span>{{ localize("Editor.VisitProgress", "Visit progress") }}</span>
              <strong>{{ state.visitProgress.percentVisited }}%</strong>
            </div>
            <div class="trip-editor-progress" aria-hidden="true">
              <span :style="{ width: `${state.visitProgress.percentVisited}%` }"></span>
            </div>
            <div class="trip-editor-panel__line trip-editor-visit-progress-entry">
              <p>{{ state.visitProgress.visitedPlaces }} / {{ state.visitProgress.totalPlaces }} {{ localize("Editor.PlacesVisited", "places visited") }}</p>
              <button type="button" class="btn btn-outline-light btn-sm" @click="isVisitProgressOpen = true">{{ localize("Editor.Visits", "Visits") }}</button>
            </div>
          </section>

          <section v-if="state.tagOrder.length > 0" class="trip-editor-panel">
            <h2>{{ localize("Editor.Tags", "Tags") }}</h2>
            <div class="trip-editor-tags">
              <span v-for="slug in state.tagOrder" :key="slug">{{ state.tagsBySlug[slug]?.name }}</span>
            </div>
          </section>

          <MapSearchControl
            v-if="mobileDrawerActive && !isMapWorkActive"
            :active-target="editorSurface.activeTarget.value"
            :antiforgery-token="antiforgeryToken"
            :completed-add-request-id="completedSearchAddRequestId ?? null"
            :editor-endpoint="editorEndpoint"
            :state="state"
            @add-place="request => emit('searchAddPlace', request)"
            @clear-preview="() => emit('searchClearPreview')"
            @preview="result => emit('searchPreview', result)"
          />
        </section>

        <section v-show="!mobileDrawerActive || activeMobileTab === 'regions'" class="trip-editor-mobile-drawer__tab trip-editor-mobile-drawer__tab--regions" :aria-label="localize('Editor.RegionsTab', 'Regions tab')" :aria-hidden="mobileDrawerActive && activeMobileTab !== 'regions'" :inert="mobileDrawerActive && activeMobileTab !== 'regions'">
          <section v-if="mobileDrawerActive" class="trip-editor-panel trip-editor-sidebar-search">
            <label class="trip-editor-field">
              <span>{{ localize("Editor.SidebarSearch", "Sidebar search") }}</span>
              <input v-model="searchQuery" type="search" autocomplete="off" :placeholder="localize('Editor.SearchTripEntities', 'Search regions, places, areas, segments')" />
            </label>
            <p v-if="isSearchActive && !hasSidebarSearchMatches" class="trip-editor-empty-state">{{ localize("Editor.NoMatchingRegionsPlacesAreasOrSegments", "No matching regions, places, areas, or segments.") }}</p>
          </section>

          <RegionManager
            :state="state"
            :editor-surface="editorSurface"
            :editor-endpoint="editorEndpoint"
            :antiforgery-token="antiforgeryToken"
            :coordinate-picker="coordinatePicker"
            :polygon-editor="polygonEditor"
            :pending-search-add="pendingSearchAdd"
            :selected-place-id="selectedPlaceId"
            :search-active="isSearchActive"
            :search-regions="sidebarSearch.regions"
            :search-place-ids-by-region-id="sidebarSearch.placesByRegionId"
            :search-area-ids-by-region-id="sidebarSearch.areasByRegionId"
            :select-place="selectPlace"
            :clear-selected-place="clearSelectedPlace"
            @mutation-applied="result => emit('mutationApplied', result)"
            @dirty-state-changed="regionDraftDirty = $event"
            @place-draft-preview-changed="preview => emit('placeDraftPreviewChanged', preview)"
            @search-add-opened="requestId => emit('searchAddOpened', requestId)"
          />
        </section>

        <section v-show="!mobileDrawerActive || activeMobileTab === 'segments'" class="trip-editor-mobile-drawer__tab trip-editor-mobile-drawer__tab--segments" :aria-label="localize('Editor.SegmentsTab', 'Segments tab')" :aria-hidden="mobileDrawerActive && activeMobileTab !== 'segments'" :inert="mobileDrawerActive && activeMobileTab !== 'segments'">
          <section v-if="mobileDrawerActive" class="trip-editor-panel trip-editor-sidebar-search">
            <label class="trip-editor-field">
              <span>{{ localize("Editor.SidebarSearch", "Sidebar search") }}</span>
              <input v-model="searchQuery" type="search" autocomplete="off" :placeholder="localize('Editor.SearchTripEntities', 'Search regions, places, areas, segments')" />
            </label>
            <p v-if="isSearchActive && !hasSidebarSearchMatches" class="trip-editor-empty-state">{{ localize("Editor.NoMatchingRegionsPlacesAreasOrSegments", "No matching regions, places, areas, or segments.") }}</p>
          </section>

          <SegmentManager
            :state="state"
            :editor-surface="editorSurface"
            :editor-endpoint="editorEndpoint"
            :antiforgery-token="antiforgeryToken"
            :hidden-segment-ids="hiddenSegmentIds"
            :active-segment-key="activeSegmentKey"
            :select-segment="selectSegment"
            :route-editor="routeEditor"
            :search-active="isSearchActive"
            :segments="filteredSegments"
            @dirty-state-changed="segmentDraftDirty = $event"
            @hidden-segment-ids-changed="ids => emit('hiddenSegmentIdsChanged', ids)"
            @mutation-applied="result => emit('mutationApplied', result)"
            @route-draft-preview-changed="preview => emit('segmentRouteDraftPreviewChanged', preview)"
            @active-segment-draft-changed="snapshot => emit('activeSegmentDraftChanged', snapshot)"
            @active-segment-cleared="key => emit('activeSegmentCleared', key)"
          />
        </section>
      </div>
    </div>

    <VisitProgressSurface
      v-if="state.permissions.canReadVisitProgress"
      :is-open="isVisitProgressOpen"
      :state="state"
      :editor-surface="editorSurface"
      @close="isVisitProgressOpen = false"
    />
  </aside>
</template>
