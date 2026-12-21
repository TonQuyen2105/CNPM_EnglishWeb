(function () {
  'use strict';

  const SEARCH_SVG =
    '<svg class="asf-search-icon" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<circle cx="11" cy="11" r="8"></circle><line x1="21" y1="21" x2="16.65" y2="16.65"></line></svg>';

  const FILTER_SVG =
    '<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">' +
    '<line x1="4" y1="6" x2="20" y2="6"></line><line x1="7" y1="12" x2="17" y2="12"></line><line x1="10" y1="18" x2="14" y2="18"></line></svg>';

  function esc(val) {
    if (val === null || val === undefined) return '';
    return String(val)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function pad2(n) {
    return String(n).padStart(2, '0');
  }

  function toIsoDate(d) {
    return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
  }

  function formatDisplayDate(iso) {
    const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(iso || '').trim());
    if (!m) return String(iso || '');
    return `${m[3]}/${m[2]}/${m[1]}`;
  }

  function formatDisplayNumber(raw, unit) {
    const n = Number(raw);
    if (isNaN(n)) return String(raw || '');
    if (unit === '₫' && Math.abs(n) >= 1000000 && n % 100000 === 0) {
      const tr = n / 1000000;
      return `${Number.isInteger(tr) ? tr : tr.toFixed(1)}tr`;
    }
    return new Intl.NumberFormat('vi-VN').format(n) + (unit ? ` ${unit}` : '');
  }

  function resolveDatePreset(presetKey) {
    const now = new Date();
    const y = now.getFullYear();
    const m = now.getMonth();
    switch (presetKey) {
      case 'today': {
        const iso = toIsoDate(now);
        return { label: 'Hôm nay', from: iso, to: iso };
      }
      case 'thisMonth': {
        const start = new Date(y, m, 1);
        const end = new Date(y, m + 1, 0);
        return { label: 'Tháng này', from: toIsoDate(start), to: toIsoDate(end) };
      }
      case 'thisQuarter': {
        const qStart = Math.floor(m / 3) * 3;
        const start = new Date(y, qStart, 1);
        const end = new Date(y, qStart + 3, 0);
        return { label: 'Quý này', from: toIsoDate(start), to: toIsoDate(end) };
      }
      case 'thisYear': {
        const start = new Date(y, 0, 1);
        const end = new Date(y, 11, 31);
        return { label: 'Năm nay', from: toIsoDate(start), to: toIsoDate(end) };
      }
      default:
        return null;
    }
  }

  function normalizeTextForMatch(str) {
    return String(str || '').toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');
  }

  function create(config) {
    const host = typeof config.container === 'string'
      ? document.querySelector(config.container)
      : config.container;
    if (!host) return null;

    const facets = (Array.isArray(config.facets) ? config.facets : []).map(f => ({
      key: String(f.key),
      label: String(f.label || f.key),
      type: f.type === 'numberRange' || f.type === 'dateRange' ? f.type : 'multi',
      unit: f.unit || '',
      step: f.step || 'any',
      searchable: Boolean(f.searchable),
      presets: Array.isArray(f.presets) ? f.presets : [],
      options: Array.isArray(f.options)
        ? f.options.map(o => ({ value: String(o.value), label: String(o.label) }))
        : []
    }));

    const onChange = typeof config.onChange === 'function' ? config.onChange : function () {};
    const searchPlaceholder = config.searchPlaceholder || 'Tìm kiếm...';
    const searchTitle = 'Gõ từ khóa; dùng OR hoặc | để tìm nhiều, -từ để loại trừ';

    let searchValue = String(config.initialSearch || '');
    let activeGroups = normalizeInitialGroups(config.initialGroups);
    let facetSearchQueries = {};
    let highlightedFacetKey = '';
    let isOpen = false;
    let searchTimer = null;
    let rangeTimer = null;

    function findFacet(key) {
      return facets.find(f => f.key === key) || null;
    }

    function isGroupActive(g) {
      if (!g) return false;
      if (Array.isArray(g.values) && g.values.length > 0) return true;
      if (g.min !== null && g.min !== undefined && g.min !== '') return true;
      if (g.max !== null && g.max !== undefined && g.max !== '') return true;
      if (g.from) return true;
      if (g.to) return true;
      return false;
    }

    function normalizeInitialGroups(list) {
      const out = [];
      (Array.isArray(list) ? list : []).forEach(item => {
        if (!item) return;
        const facet = findFacet(String(item.field || ''));
        if (!facet) return;
        const join = out.length === 0 ? 'and' : (String(item.join || 'and').toLowerCase() === 'or' ? 'or' : 'and');
        if (facet.type === 'multi') {
          const vals = Array.isArray(item.values)
            ? Array.from(new Set(item.values.map(v => String(v).trim()).filter(Boolean)))
            : [];
          if (vals.length === 0) return;
          out.push({ field: facet.key, join, values: vals });
        } else if (facet.type === 'numberRange') {
          const min = item.min !== undefined && item.min !== null && item.min !== '' ? Number(item.min) : null;
          const max = item.max !== undefined && item.max !== null && item.max !== '' ? Number(item.max) : null;
          if ((min === null || isNaN(min)) && (max === null || isNaN(max))) return;
          out.push({
            field: facet.key,
            join,
            min: min !== null && !isNaN(min) ? min : null,
            max: max !== null && !isNaN(max) ? max : null
          });
        } else if (facet.type === 'dateRange') {
          const from = item.from ? String(item.from).trim() : '';
          const to = item.to ? String(item.to).trim() : '';
          if (!from && !to) return;
          out.push({ field: facet.key, join, from: from || null, to: to || null });
        }
      });
      return out;
    }

    function getGroup(fieldKey) {
      return activeGroups.find(g => g.field === fieldKey) || null;
    }

    function upsertGroup(fieldKey, patchFn) {
      const idx = activeGroups.findIndex(g => g.field === fieldKey);
      if (idx >= 0) {
        const next = Object.assign({}, activeGroups[idx]);
        patchFn(next);
        if (!isGroupActive(next)) {
          activeGroups.splice(idx, 1);
          if (activeGroups.length > 0) activeGroups[0].join = 'and';
        } else {
          activeGroups[idx] = next;
        }
      } else {
        const next = { field: fieldKey, join: 'and' };
        patchFn(next);
        if (isGroupActive(next)) {
          activeGroups.push(next);
        }
      }
    }

    function removeGroup(fieldKey) {
      activeGroups = activeGroups.filter(g => g.field !== fieldKey);
      if (activeGroups.length > 0) activeGroups[0].join = 'and';
    }

    function serializeGroups() {
      return activeGroups.map((g, i) => {
        const obj = { field: g.field, join: i === 0 ? 'and' : (g.join === 'or' ? 'or' : 'and') };
        if (Array.isArray(g.values) && g.values.length > 0) obj.values = g.values.slice();
        if (g.min !== undefined && g.min !== null) obj.min = g.min;
        if (g.max !== undefined && g.max !== null) obj.max = g.max;
        if (g.from) obj.from = g.from;
        if (g.to) obj.to = g.to;
        return obj;
      });
    }

    function getState() {
      const groups = serializeGroups();
      return {
        search: searchValue.trim(),
        groups,
        filtersParam: groups.length > 0 ? JSON.stringify(groups) : ''
      };
    }

    function emitChange() {
      onChange(getState());
    }

    function formatChipSummary(facet, group) {
      if (facet.type === 'multi') {
        const labels = (group.values || []).map(v => {
          const opt = facet.options.find(o => o.value === String(v));
          return opt ? opt.label : String(v);
        });
        if (labels.length <= 2) return labels.join(', ');
        return `${labels[0]}, ${labels[1]} +${labels.length - 2}`;
      }
      if (facet.type === 'numberRange') {
        const hasMin = group.min !== null && group.min !== undefined;
        const hasMax = group.max !== null && group.max !== undefined;
        if (hasMin && hasMax) {
          return `${formatDisplayNumber(group.min, facet.unit)} – ${formatDisplayNumber(group.max, facet.unit)}`;
        }
        if (hasMin) return `≥ ${formatDisplayNumber(group.min, facet.unit)}`;
        if (hasMax) return `≤ ${formatDisplayNumber(group.max, facet.unit)}`;
      }
      if (facet.type === 'dateRange') {
        if (group.from && group.to) {
          if (group.from === group.to) return formatDisplayDate(group.from);
          return `${formatDisplayDate(group.from)} – ${formatDisplayDate(group.to)}`;
        }
        if (group.from) return `từ ${formatDisplayDate(group.from)}`;
        if (group.to) return `đến ${formatDisplayDate(group.to)}`;
      }
      return '';
    }

    const root = document.createElement('div');
    root.className = 'asf-root';
    root.innerHTML =
      `<div class="asf-bar">` +
        `<div class="asf-search-wrap">` +
          SEARCH_SVG +
          `<input type="search" class="form-control asf-search-input" placeholder="${esc(searchPlaceholder)}" title="${esc(searchTitle)}" value="${esc(searchValue)}">` +
        `</div>` +
        `<button type="button" class="asf-trigger-btn" data-asf-toggle aria-expanded="false">` +
          FILTER_SVG +
          `<span>Bộ lọc</span>` +
          `<span class="asf-badge" data-asf-badge style="display: none;">0</span>` +
        `</button>` +
        `<button type="button" class="asf-clear-btn" data-asf-clear style="display: none;">Xóa lọc</button>` +
      `</div>` +
      `<div class="asf-popover" data-asf-popover style="display: none;">` +
        `<div class="asf-popover-body" data-asf-body></div>` +
        `<div class="asf-popover-footer">` +
          `<button type="button" class="btn btn-sm btn-secondary" data-asf-reset>Đặt lại</button>` +
          `<button type="button" class="btn btn-sm btn-primary" data-asf-done>Xong</button>` +
        `</div>` +
      `</div>` +
      `<div class="asf-chips" data-asf-chips style="display: none;"></div>`;

    host.innerHTML = '';
    host.appendChild(root);

    const searchInput = root.querySelector('.asf-search-input');
    const toggleBtn = root.querySelector('[data-asf-toggle]');
    const badgeEl = root.querySelector('[data-asf-badge]');
    const clearBtn = root.querySelector('[data-asf-clear]');
    const popoverEl = root.querySelector('[data-asf-popover]');
    const bodyEl = root.querySelector('[data-asf-body]');
    const resetBtn = root.querySelector('[data-asf-reset]');
    const doneBtn = root.querySelector('[data-asf-done]');
    const chipsEl = root.querySelector('[data-asf-chips]');

    function renderBarMeta() {
      const count = activeGroups.length;
      if (count > 0) {
        badgeEl.textContent = String(count);
        badgeEl.style.display = 'inline-flex';
      } else {
        badgeEl.style.display = 'none';
      }
      toggleBtn.classList.toggle('has-filters', count > 0);
      toggleBtn.classList.toggle('is-active', isOpen);
      toggleBtn.setAttribute('aria-expanded', isOpen ? 'true' : 'false');

      const hasAny = searchValue.trim().length > 0 || count > 0;
      clearBtn.style.display = hasAny ? 'inline-flex' : 'none';
    }

    function renderChips() {
      if (activeGroups.length === 0) {
        chipsEl.style.display = 'none';
        chipsEl.innerHTML = '';
        return;
      }

      chipsEl.style.display = 'flex';
      chipsEl.innerHTML = activeGroups.map((g, idx) => {
        const facet = findFacet(g.field);
        if (!facet) return '';
        const joinHtml = idx === 0
          ? ''
          : `<button type="button" class="asf-join-pill ${g.join === 'or' ? 'is-or' : 'is-and'}" data-asf-toggle-join="${idx}" title="Bấm để chuyển giữa VÀ và HOẶC">${g.join === 'or' ? 'HOẶC' : 'VÀ'}</button>`;
        return (
          joinHtml +
          `<span class="asf-chip">` +
            `<span class="asf-chip-body" data-asf-open-facet="${esc(facet.key)}" title="Bấm để chỉnh sửa nhóm lọc">` +
              `<span class="asf-chip-field">${esc(facet.label)}:</span>` +
              `<strong>${esc(formatChipSummary(facet, g))}</strong>` +
            `</span>` +
            `<button type="button" class="asf-chip-remove" data-asf-remove-group="${esc(facet.key)}" aria-label="Xóa nhóm lọc">&times;</button>` +
          `</span>`
        );
      }).join('');
    }

    function renderMultiFacetHtml(facet, group) {
      const selectedSet = new Set((group && Array.isArray(group.values)) ? group.values : []);
      const showSearch = facet.searchable || facet.options.length > 8;
      const filterText = facetSearchQueries[facet.key] || '';
      const normFilter = normalizeTextForMatch(filterText.trim());
      const visibleOptions = normFilter
        ? facet.options.filter(o => normalizeTextForMatch(o.label).includes(normFilter))
        : facet.options;

      const pillsHtml = visibleOptions.length > 0
        ? visibleOptions.map(o =>
            `<button type="button" class="asf-pill${selectedSet.has(o.value) ? ' is-selected' : ''}" data-asf-pill="${esc(facet.key)}" data-asf-val="${esc(o.value)}">${esc(o.label)}</button>`
          ).join('')
        : '<span class="asf-facet-hint">Không có lựa chọn phù hợp</span>';

      return (
        `<div class="asf-facet-group${highlightedFacetKey === facet.key ? ' is-highlighted' : ''}" data-asf-group-el="${esc(facet.key)}">` +
          `<div class="asf-facet-head">` +
            `<span class="asf-facet-label">${esc(facet.label)}</span>` +
            (showSearch
              ? `<input type="search" class="form-control asf-facet-search" data-asf-facet-search="${esc(facet.key)}" placeholder="Lọc nhanh..." value="${esc(filterText)}">`
              : '') +
          `</div>` +
          `<div class="asf-pills-wrap${facet.options.length > 8 ? ' is-scrollable' : ''}" data-asf-pills-wrap="${esc(facet.key)}">${pillsHtml}</div>` +
        `</div>`
      );
    }

    function renderNumberRangeFacetHtml(facet, group) {
      const minVal = group && group.min !== null && group.min !== undefined ? String(group.min) : '';
      const maxVal = group && group.max !== null && group.max !== undefined ? String(group.max) : '';
      const presetsHtml = facet.presets.length > 0
        ? `<div class="asf-range-presets">` +
          facet.presets.map((p, pIdx) => {
            const pMin = p.min !== undefined && p.min !== null ? Number(p.min) : null;
            const pMax = p.max !== undefined && p.max !== null ? Number(p.max) : null;
            const gMin = group && group.min !== undefined ? group.min : null;
            const gMax = group && group.max !== undefined ? group.max : null;
            const isSel = (pMin === gMin) && (pMax === gMax) && (pMin !== null || pMax !== null);
            return `<button type="button" class="asf-preset-pill${isSel ? ' is-selected' : ''}" data-asf-num-preset="${esc(facet.key)}" data-asf-preset-idx="${pIdx}">${esc(p.label)}</button>`;
          }).join('') +
          `</div>`
        : '';

      return (
        `<div class="asf-facet-group${highlightedFacetKey === facet.key ? ' is-highlighted' : ''}" data-asf-group-el="${esc(facet.key)}">` +
          `<div class="asf-facet-head">` +
            `<span class="asf-facet-label">${esc(facet.label)}${facet.unit ? ` (${esc(facet.unit)})` : ''}</span>` +
          `</div>` +
          presetsHtml +
          `<div class="asf-range-inputs">` +
            `<input type="number" class="form-control asf-range-input" data-asf-min="${esc(facet.key)}" placeholder="Từ" step="${esc(facet.step)}" value="${esc(minVal)}">` +
            `<span class="asf-range-sep">–</span>` +
            `<input type="number" class="form-control asf-range-input" data-asf-max="${esc(facet.key)}" placeholder="Đến" step="${esc(facet.step)}" value="${esc(maxVal)}">` +
          `</div>` +
        `</div>`
      );
    }

    function renderDateRangeFacetHtml(facet, group) {
      const fromVal = group && group.from ? group.from : '';
      const toVal = group && group.to ? group.to : '';
      const presetKeys = facet.presets.length > 0 ? facet.presets : ['today', 'thisMonth', 'thisQuarter', 'thisYear'];
      const presetsHtml = `<div class="asf-range-presets">` +
        presetKeys.map(pk => {
          const resolved = resolveDatePreset(pk);
          if (!resolved) return '';
          const isSel = fromVal === resolved.from && toVal === resolved.to;
          return `<button type="button" class="asf-preset-pill${isSel ? ' is-selected' : ''}" data-asf-date-preset="${esc(facet.key)}" data-asf-preset-key="${esc(pk)}">${esc(resolved.label)}</button>`;
        }).join('') +
        `</div>`;

      return (
        `<div class="asf-facet-group${highlightedFacetKey === facet.key ? ' is-highlighted' : ''}" data-asf-group-el="${esc(facet.key)}">` +
          `<div class="asf-facet-head">` +
            `<span class="asf-facet-label">${esc(facet.label)}</span>` +
          `</div>` +
          presetsHtml +
          `<div class="asf-range-inputs">` +
            `<input type="date" class="form-control asf-range-input" data-asf-from="${esc(facet.key)}" value="${esc(fromVal)}">` +
            `<span class="asf-range-sep">–</span>` +
            `<input type="date" class="form-control asf-range-input" data-asf-to="${esc(facet.key)}" value="${esc(toVal)}">` +
          `</div>` +
        `</div>`
      );
    }

    function renderPopover() {
      bodyEl.innerHTML = facets.map(facet => {
        const group = getGroup(facet.key);
        if (facet.type === 'numberRange') return renderNumberRangeFacetHtml(facet, group);
        if (facet.type === 'dateRange') return renderDateRangeFacetHtml(facet, group);
        return renderMultiFacetHtml(facet, group);
      }).join('');
    }

    function openPopover(focusFacetKey) {
      isOpen = true;
      highlightedFacetKey = focusFacetKey || '';
      renderPopover();
      popoverEl.style.display = 'block';
      renderBarMeta();

      if (focusFacetKey) {
        const target = bodyEl.querySelector(`[data-asf-group-el="${focusFacetKey}"]`);
        if (target && typeof target.scrollIntoView === 'function') {
          target.scrollIntoView({ block: 'nearest' });
        }
      }
    }

    function closePopover() {
      if (!isOpen) return;
      isOpen = false;
      highlightedFacetKey = '';
      popoverEl.style.display = 'none';
      renderBarMeta();
    }

    function refreshAllUI() {
      renderBarMeta();
      renderChips();
      if (isOpen) renderPopover();
    }

    function resetAll(silent) {
      if (searchTimer) { clearTimeout(searchTimer); searchTimer = null; }
      if (rangeTimer) { clearTimeout(rangeTimer); rangeTimer = null; }
      searchValue = '';
      searchInput.value = '';
      activeGroups = [];
      facetSearchQueries = {};
      highlightedFacetKey = '';
      refreshAllUI();
      if (!silent) emitChange();
    }

    function setGroups(groups, silent) {
      activeGroups = normalizeInitialGroups(groups);
      refreshAllUI();
      if (!silent) emitChange();
    }

    function updateFacetOptions(key, options) {
      const facet = findFacet(key);
      if (!facet) return;
      facet.options = (Array.isArray(options) ? options : []).map(o => ({
        value: String(o.value),
        label: String(o.label)
      }));
      refreshAllUI();
    }

    // Smart Search input (260ms debounce)
    searchInput.addEventListener('input', () => {
      searchValue = searchInput.value;
      renderBarMeta();
      if (searchTimer) clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        searchTimer = null;
        emitChange();
      }, 260);
    });

    searchInput.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        if (searchTimer) { clearTimeout(searchTimer); searchTimer = null; }
        searchValue = searchInput.value;
        renderBarMeta();
        emitChange();
      }
    });

    toggleBtn.addEventListener('click', (e) => {
      e.stopPropagation();
      if (isOpen) closePopover();
      else openPopover('');
    });

    clearBtn.addEventListener('click', () => resetAll(false));

    resetBtn.addEventListener('click', () => {
      const hadAny = activeGroups.length > 0;
      activeGroups = [];
      facetSearchQueries = {};
      refreshAllUI();
      if (hadAny) emitChange();
    });

    doneBtn.addEventListener('click', closePopover);

    // Popover interactions
    bodyEl.addEventListener('click', (e) => {
      const pill = e.target.closest('[data-asf-pill]');
      if (pill) {
        const key = pill.getAttribute('data-asf-pill');
        const val = pill.getAttribute('data-asf-val');
        upsertGroup(key, (g) => {
          const list = Array.isArray(g.values) ? g.values.slice() : [];
          const pos = list.indexOf(val);
          if (pos >= 0) list.splice(pos, 1);
          else list.push(val);
          g.values = list;
        });
        refreshAllUI();
        emitChange();
        return;
      }

      const numPresetBtn = e.target.closest('[data-asf-num-preset]');
      if (numPresetBtn) {
        const key = numPresetBtn.getAttribute('data-asf-num-preset');
        const idx = Number(numPresetBtn.getAttribute('data-asf-preset-idx'));
        const facet = findFacet(key);
        const preset = facet && facet.presets[idx];
        if (!preset) return;
        const pMin = preset.min !== undefined && preset.min !== null ? Number(preset.min) : null;
        const pMax = preset.max !== undefined && preset.max !== null ? Number(preset.max) : null;
        const cur = getGroup(key);
        const isSame = cur && cur.min === pMin && cur.max === pMax;
        if (isSame) {
          removeGroup(key);
        } else {
          upsertGroup(key, (g) => {
            g.min = pMin;
            g.max = pMax;
          });
        }
        refreshAllUI();
        emitChange();
        return;
      }

      const datePresetBtn = e.target.closest('[data-asf-date-preset]');
      if (datePresetBtn) {
        const key = datePresetBtn.getAttribute('data-asf-date-preset');
        const pk = datePresetBtn.getAttribute('data-asf-preset-key');
        const resolved = resolveDatePreset(pk);
        if (!resolved) return;
        const cur = getGroup(key);
        const isSame = cur && cur.from === resolved.from && cur.to === resolved.to;
        if (isSame) {
          removeGroup(key);
        } else {
          upsertGroup(key, (g) => {
            g.from = resolved.from;
            g.to = resolved.to;
          });
        }
        refreshAllUI();
        emitChange();
      }
    });

    bodyEl.addEventListener('input', (e) => {
      const fSearch = e.target.closest('[data-asf-facet-search]');
      if (fSearch) {
        const key = fSearch.getAttribute('data-asf-facet-search');
        facetSearchQueries[key] = fSearch.value;
        const facet = findFacet(key);
        const wrap = bodyEl.querySelector(`[data-asf-pills-wrap="${key}"]`);
        if (facet && wrap) {
          const cur = getGroup(key);
          const selectedSet = new Set((cur && Array.isArray(cur.values)) ? cur.values : []);
          const normFilter = normalizeTextForMatch(fSearch.value.trim());
          const visibleOptions = normFilter
            ? facet.options.filter(o => normalizeTextForMatch(o.label).includes(normFilter))
            : facet.options;
          wrap.innerHTML = visibleOptions.length > 0
            ? visibleOptions.map(o =>
                `<button type="button" class="asf-pill${selectedSet.has(o.value) ? ' is-selected' : ''}" data-asf-pill="${esc(facet.key)}" data-asf-val="${esc(o.value)}">${esc(o.label)}</button>`
              ).join('')
            : '<span class="asf-facet-hint">Không có lựa chọn phù hợp</span>';
        }
        return;
      }

      const minEl = e.target.closest('[data-asf-min]');
      const maxEl = e.target.closest('[data-asf-max]');
      if (minEl || maxEl) {
        const el = minEl || maxEl;
        const key = el.getAttribute(minEl ? 'data-asf-min' : 'data-asf-max');
        const raw = el.value.trim();
        const parsed = raw === '' ? null : Number(raw);
        const val = parsed !== null && !isNaN(parsed) ? parsed : null;
        upsertGroup(key, (g) => {
          if (minEl) g.min = val;
          else g.max = val;
        });
        renderBarMeta();
        renderChips();
        if (rangeTimer) clearTimeout(rangeTimer);
        rangeTimer = setTimeout(() => {
          rangeTimer = null;
          emitChange();
        }, 260);
      }
    });

    bodyEl.addEventListener('change', (e) => {
      const fromEl = e.target.closest('[data-asf-from]');
      const toEl = e.target.closest('[data-asf-to]');
      if (fromEl || toEl) {
        const el = fromEl || toEl;
        const key = el.getAttribute(fromEl ? 'data-asf-from' : 'data-asf-to');
        const val = el.value.trim() || null;
        upsertGroup(key, (g) => {
          if (fromEl) g.from = val;
          else g.to = val;
        });
        refreshAllUI();
        emitChange();
      }
    });

    // Active Filter Chips & Clickable Join Pills (VÀ <-> HOẶC)
    chipsEl.addEventListener('click', (e) => {
      const joinBtn = e.target.closest('[data-asf-toggle-join]');
      if (joinBtn) {
        const idx = Number(joinBtn.getAttribute('data-asf-toggle-join'));
        if (idx > 0 && activeGroups[idx]) {
          activeGroups[idx].join = activeGroups[idx].join === 'or' ? 'and' : 'or';
          renderChips();
          emitChange();
        }
        return;
      }

      const removeBtn = e.target.closest('[data-asf-remove-group]');
      if (removeBtn) {
        const key = removeBtn.getAttribute('data-asf-remove-group');
        removeGroup(key);
        refreshAllUI();
        emitChange();
        return;
      }

      const chipBody = e.target.closest('[data-asf-open-facet]');
      if (chipBody) {
        e.stopPropagation();
        openPopover(chipBody.getAttribute('data-asf-open-facet'));
      }
    });

    document.addEventListener('click', (e) => {
      if (!isOpen) return;
      if (!root.contains(e.target)) {
        closePopover();
      }
    });

    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && isOpen) {
        e.stopPropagation();
        closePopover();
      }
    }, true);

    renderBarMeta();
    renderChips();

    return {
      getState,
      reset: resetAll,
      setGroups,
      updateFacetOptions
    };
  }

  window.AdminSmartFilter = { create };
})();
