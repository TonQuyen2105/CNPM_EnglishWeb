(function () {
  'use strict';

  const OVERLAY_ID = 'admin-pdf-preview-overlay';
  const STYLE_ID = 'admin-pdf-preview-styles';
  const PAGE_STYLE_ID = 'admin-pdf-page-orientation-style';

  function esc(val) {
    if (val === null || val === undefined) return '';
    return String(val)
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&#39;');
  }

  function fmtCurrency(val) {
    return new Intl.NumberFormat('vi-VN').format(Math.round(Number(val) || 0)) + ' ₫';
  }

  function fmtDate(val) {
    if (!val) return '--';
    const d = new Date(val);
    if (isNaN(d.getTime())) return String(val);
    const dd = String(d.getDate()).padStart(2, '0');
    const mm = String(d.getMonth() + 1).padStart(2, '0');
    return `${dd}/${mm}/${d.getFullYear()}`;
  }

  function fmtNowDateTime() {
    const now = new Date();
    const dd = String(now.getDate()).padStart(2, '0');
    const mm = String(now.getMonth() + 1).padStart(2, '0');
    const yyyy = now.getFullYear();
    const hh = String(now.getHours()).padStart(2, '0');
    const mi = String(now.getMinutes()).padStart(2, '0');
    return {
      full: `${dd}/${mm}/${yyyy} ${hh}:${mi}`,
      vnDateLine: `Ngày ${dd} tháng ${mm} năm ${yyyy}`,
      code: `${yyyy}${mm}${dd}-${hh}${mi}`
    };
  }

  function ensureStyles() {
    if (document.getElementById(STYLE_ID)) return;
    const style = document.createElement('style');
    style.id = STYLE_ID;
    style.textContent = `
      #${OVERLAY_ID} {
        position: fixed;
        inset: 0;
        z-index: 99999;
        background: rgba(15, 23, 42, 0.78);
        backdrop-filter: blur(3px);
        display: none;
        flex-direction: column;
        font-family: 'Be Vietnam Pro', 'Segoe UI', Arial, sans-serif;
      }
      #${OVERLAY_ID}.open {
        display: flex;
      }
      #${OVERLAY_ID} .pdf-preview-toolbar {
        flex: 0 0 auto;
        background: #0F172A;
        color: #F8FAFC;
        padding: 12px 20px;
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 14px;
        flex-wrap: wrap;
        border-bottom: 1px solid rgba(148, 163, 184, 0.25);
        box-shadow: 0 2px 10px rgba(0, 0, 0, 0.25);
      }
      #${OVERLAY_ID} .pdf-toolbar-left {
        display: flex;
        align-items: center;
        gap: 12px;
        min-width: 0;
      }
      #${OVERLAY_ID} .pdf-toolbar-icon {
        width: 36px;
        height: 36px;
        border-radius: 8px;
        background: #2563EB;
        color: #FFFFFF;
        display: flex;
        align-items: center;
        justify-content: center;
        flex-shrink: 0;
      }
      #${OVERLAY_ID} .pdf-toolbar-title {
        font-size: 0.95rem;
        font-weight: 700;
        color: #FFFFFF;
        line-height: 1.25;
      }
      #${OVERLAY_ID} .pdf-toolbar-sub {
        font-size: 0.76rem;
        color: #94A3B8;
        margin-top: 2px;
      }
      #${OVERLAY_ID} .pdf-toolbar-controls {
        display: flex;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
      }
      #${OVERLAY_ID} .pdf-section-toggles {
        display: flex;
        align-items: center;
        gap: 10px;
        flex-wrap: wrap;
        padding: 5px 12px;
        border-radius: 8px;
        background: rgba(255, 255, 255, 0.08);
        font-size: 0.78rem;
      }
      #${OVERLAY_ID} .pdf-section-toggles label {
        display: inline-flex;
        align-items: center;
        gap: 5px;
        cursor: pointer;
        color: #E2E8F0;
        user-select: none;
        margin: 0;
      }
      #${OVERLAY_ID} .pdf-orient-select {
        background: #1E293B;
        color: #F8FAFC;
        border: 1px solid #475569;
        border-radius: 6px;
        padding: 6px 10px;
        font-size: 0.8rem;
        cursor: pointer;
      }
      #${OVERLAY_ID} .pdf-btn-print {
        background: #2563EB;
        color: #FFFFFF;
        border: none;
        border-radius: 7px;
        padding: 8px 16px;
        font-size: 0.84rem;
        font-weight: 600;
        cursor: pointer;
        display: inline-flex;
        align-items: center;
        gap: 7px;
        transition: background 0.15s ease;
      }
      #${OVERLAY_ID} .pdf-btn-print:hover {
        background: #1D4ED8;
      }
      #${OVERLAY_ID} .pdf-btn-close {
        background: rgba(255, 255, 255, 0.12);
        color: #F8FAFC;
        border: 1px solid rgba(148, 163, 184, 0.35);
        border-radius: 7px;
        padding: 8px 14px;
        font-size: 0.84rem;
        font-weight: 500;
        cursor: pointer;
      }
      #${OVERLAY_ID} .pdf-btn-close:hover {
        background: rgba(255, 255, 255, 0.2);
      }
      #${OVERLAY_ID} .pdf-preview-viewport {
        flex: 1 1 auto;
        overflow-y: auto;
        padding: 28px 18px 48px;
        display: flex;
        justify-content: center;
        align-items: flex-start;
      }
      #${OVERLAY_ID} .pdf-paper-sheet {
        background: #FFFFFF;
        color: #0F172A;
        width: 210mm;
        max-width: 100%;
        min-height: 297mm;
        padding: 16mm 15mm 18mm;
        box-sizing: border-box;
        box-shadow: 0 14px 40px rgba(0, 0, 0, 0.35);
        border-radius: 3px;
        font-size: 12.5px;
        line-height: 1.5;
      }
      #${OVERLAY_ID} .pdf-paper-sheet.landscape {
        width: 297mm;
        min-height: 210mm;
        padding: 13mm 14mm 15mm;
      }

      /* Formal Vietnamese Report Header */
      .pdf-doc-header {
        display: flex;
        justify-content: space-between;
        align-items: flex-start;
        gap: 16px;
        padding-bottom: 10px;
        border-bottom: 2px solid #1E293B;
        margin-bottom: 16px;
      }
      .pdf-org-block {
        text-align: left;
      }
      .pdf-org-name {
        font-size: 13px;
        font-weight: 800;
        letter-spacing: 0.3px;
        color: #0F172A;
        text-transform: uppercase;
      }
      .pdf-org-dept {
        font-size: 11.5px;
        font-weight: 600;
        color: #334155;
        margin-top: 2px;
      }
      .pdf-org-contact {
        font-size: 10.5px;
        color: #64748B;
        margin-top: 2px;
      }
      .pdf-national-block {
        text-align: center;
      }
      .pdf-national-title {
        font-size: 12px;
        font-weight: 800;
        text-transform: uppercase;
        color: #0F172A;
      }
      .pdf-national-motto {
        font-size: 11.5px;
        font-weight: 700;
        color: #1E293B;
        margin-top: 2px;
        padding-bottom: 4px;
        border-bottom: 1px solid #334155;
        display: inline-block;
      }

      .pdf-title-block {
        text-align: center;
        margin: 14px 0 16px;
      }
      .pdf-doc-title {
        font-size: 18px;
        font-weight: 800;
        text-transform: uppercase;
        color: #0F172A;
        margin: 0 0 4px;
        letter-spacing: 0.4px;
      }
      .pdf-doc-subtitle {
        font-size: 12.5px;
        color: #334155;
        font-weight: 600;
        margin: 0;
      }
      .pdf-meta-bar {
        display: flex;
        justify-content: space-between;
        flex-wrap: wrap;
        gap: 8px 18px;
        margin-top: 12px;
        padding: 7px 12px;
        background: #F8FAFC;
        border: 1px solid #CBD5E1;
        border-radius: 4px;
        font-size: 11.5px;
        color: #334155;
      }
      .pdf-section {
        margin-top: 16px;
      }
      .pdf-section.pdf-hidden-section {
        display: none !important;
      }
      .pdf-section-heading {
        font-size: 13px;
        font-weight: 800;
        text-transform: uppercase;
        color: #0F172A;
        margin: 0 0 8px;
        padding-bottom: 4px;
        border-bottom: 1.5px solid #CBD5E1;
      }
      .pdf-kpi-grid {
        display: grid;
        grid-template-columns: repeat(4, 1fr);
        gap: 10px;
        margin-bottom: 8px;
      }
      .pdf-kpi-grid.cols-3 {
        grid-template-columns: repeat(3, 1fr);
      }
      .pdf-kpi-box {
        border: 1px solid #CBD5E1;
        border-radius: 4px;
        padding: 9px 11px;
        background: #F8FAFC;
        break-inside: avoid;
      }
      .pdf-kpi-label {
        font-size: 10.5px;
        color: #475569;
        font-weight: 600;
        text-transform: uppercase;
      }
      .pdf-kpi-value {
        font-size: 15px;
        font-weight: 800;
        color: #0F172A;
        margin: 3px 0 2px;
      }
      .pdf-kpi-note {
        font-size: 10.5px;
        color: #64748B;
      }

      .pdf-table {
        width: 100%;
        border-collapse: collapse;
        font-size: 11.5px;
        margin-bottom: 6px;
      }
      .pdf-table thead {
        display: table-header-group;
      }
      .pdf-table tr {
        break-inside: avoid;
        page-break-inside: avoid;
      }
      .pdf-table th,
      .pdf-table td {
        border: 1px solid #94A3B8;
        padding: 6px 8px;
        vertical-align: middle;
        word-break: break-word;
      }
      .pdf-table th {
        background: #F1F5F9;
        color: #0F172A;
        font-weight: 700;
        text-align: left;
      }
      .pdf-table td.num,
      .pdf-table th.num {
        text-align: right;
        white-space: nowrap;
      }
      .pdf-table td.center,
      .pdf-table th.center {
        text-align: center;
      }
      .pdf-table tfoot td {
        background: #F8FAFC;
        font-weight: 700;
        border-top: 1.5px solid #475569;
      }
      .pdf-mini-bar-wrap {
        display: flex;
        align-items: center;
        gap: 6px;
      }
      .pdf-mini-bar-track {
        flex: 1;
        height: 7px;
        background: #E2E8F0;
        border-radius: 3px;
        overflow: hidden;
        min-width: 48px;
      }
      .pdf-mini-bar-fill {
        height: 100%;
        background: #1D4ED8;
      }
      .pdf-note-box {
        font-size: 11px;
        color: #334155;
        background: #F8FAFC;
        border-left: 3px solid #2563EB;
        padding: 6px 10px;
        margin-bottom: 8px;
      }
      .pdf-signature-block {
        margin-top: 26px;
        break-inside: avoid;
        page-break-inside: avoid;
      }
      .pdf-signature-date {
        text-align: right;
        font-style: italic;
        font-size: 11.5px;
        color: #334155;
        margin-bottom: 10px;
      }
      .pdf-signature-grid {
        display: grid;
        grid-template-columns: repeat(3, 1fr);
        gap: 16px;
        text-align: center;
      }
      .pdf-sign-title {
        font-size: 12px;
        font-weight: 700;
        color: #0F172A;
        text-transform: uppercase;
      }
      .pdf-sign-hint {
        font-size: 10.5px;
        font-style: italic;
        color: #64748B;
        margin-top: 2px;
      }
      .pdf-sign-space {
        height: 58px;
      }
      .pdf-doc-footer {
        margin-top: 18px;
        padding-top: 8px;
        border-top: 1px dashed #CBD5E1;
        display: flex;
        justify-content: space-between;
        font-size: 10px;
        color: #64748B;
      }

      /* Print Rules: hide everything on page except the A4 PDF report sheet */
      @media print {
        body.admin-pdf-printing > *:not(#${OVERLAY_ID}) {
          display: none !important;
        }
        body.admin-pdf-printing {
          margin: 0 !important;
          padding: 0 !important;
          background: #FFFFFF !important;
          overflow: visible !important;
        }
        body.admin-pdf-printing #${OVERLAY_ID} {
          position: static !important;
          display: block !important;
          background: #FFFFFF !important;
          backdrop-filter: none !important;
          inset: auto !important;
        }
        body.admin-pdf-printing #${OVERLAY_ID} .pdf-preview-toolbar {
          display: none !important;
        }
        body.admin-pdf-printing #${OVERLAY_ID} .pdf-preview-viewport {
          padding: 0 !important;
          overflow: visible !important;
          display: block !important;
        }
        body.admin-pdf-printing #${OVERLAY_ID} .pdf-paper-sheet,
        body.admin-pdf-printing #${OVERLAY_ID} .pdf-paper-sheet.landscape {
          width: 100% !important;
          min-height: auto !important;
          margin: 0 !important;
          padding: 0 !important;
          box-shadow: none !important;
          border-radius: 0 !important;
        }
        * {
          -webkit-print-color-adjust: exact !important;
          print-color-adjust: exact !important;
        }
      }
    `;
    document.head.appendChild(style);
  }

  function applyPageOrientation(orientation) {
    let pageStyle = document.getElementById(PAGE_STYLE_ID);
    if (!pageStyle) {
      pageStyle = document.createElement('style');
      pageStyle.id = PAGE_STYLE_ID;
      document.head.appendChild(pageStyle);
    }
    const isLandscape = orientation === 'landscape';
    pageStyle.textContent = `@page { size: A4 ${isLandscape ? 'landscape' : 'portrait'}; margin: 12mm; }`;
    const sheet = document.querySelector(`#${OVERLAY_ID} .pdf-paper-sheet`);
    if (sheet) {
      sheet.classList.toggle('landscape', isLandscape);
    }
  }

  let currentFileTitle = 'Bao-cao-PDF';
  let originalDocumentTitle = '';

  function ensureOverlay() {
    ensureStyles();
    let overlay = document.getElementById(OVERLAY_ID);
    if (overlay) return overlay;

    overlay = document.createElement('div');
    overlay.id = OVERLAY_ID;
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-modal', 'true');
    overlay.innerHTML = `
      <div class="pdf-preview-toolbar">
        <div class="pdf-toolbar-left">
          <div class="pdf-toolbar-icon" aria-hidden="true">
            <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <polyline points="6 9 6 2 18 2 18 9"></polyline>
              <path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2"></path>
              <rect x="6" y="14" width="12" height="8"></rect>
            </svg>
          </div>
          <div>
            <div class="pdf-toolbar-title" id="admin-pdf-toolbar-title">Khung in ấn tài liệu Báo cáo PDF</div>
            <div class="pdf-toolbar-sub">Bấm "In / Lưu tài liệu PDF" và chọn <strong>Save as PDF</strong> (Lưu dưới dạng PDF) để tải về máy</div>
          </div>
        </div>
        <div class="pdf-toolbar-controls">
          <div class="pdf-section-toggles" id="admin-pdf-section-toggles" style="display: none;"></div>
          <select class="pdf-orient-select" id="admin-pdf-orient-select" title="Hướng giấy in">
            <option value="portrait">Khổ A4 dọc</option>
            <option value="landscape">Khổ A4 ngang</option>
          </select>
          <button type="button" class="pdf-btn-print" id="admin-pdf-btn-print">
            <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2">
              <polyline points="6 9 6 2 18 2 18 9"></polyline>
              <path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2"></path>
              <rect x="6" y="14" width="12" height="8"></rect>
            </svg>
            In / Lưu tài liệu PDF
          </button>
          <button type="button" class="pdf-btn-close" id="admin-pdf-btn-close">Đóng</button>
        </div>
      </div>
      <div class="pdf-preview-viewport" id="admin-pdf-viewport">
        <div class="pdf-paper-sheet" id="admin-pdf-paper-sheet"></div>
      </div>
    `;
    document.body.appendChild(overlay);

    const close = () => {
      overlay.classList.remove('open');
      document.body.classList.remove('admin-pdf-printing');
    };

    document.getElementById('admin-pdf-btn-close').addEventListener('click', close);
    overlay.addEventListener('click', (e) => {
      if (e.target === overlay || e.target.id === 'admin-pdf-viewport') close();
    });
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && overlay.classList.contains('open')) close();
    });

    document.getElementById('admin-pdf-orient-select').addEventListener('change', (e) => {
      applyPageOrientation(e.target.value);
    });

    document.getElementById('admin-pdf-btn-print').addEventListener('click', () => {
      originalDocumentTitle = document.title;
      document.title = currentFileTitle || 'Bao-cao-PDF';
      document.body.classList.add('admin-pdf-printing');
      setTimeout(() => {
        window.print();
      }, 60);
    });

    window.addEventListener('afterprint', () => {
      if (document.body.classList.contains('admin-pdf-printing')) {
        document.body.classList.remove('admin-pdf-printing');
        if (originalDocumentTitle) {
          document.title = originalDocumentTitle;
        }
      }
    });

    return overlay;
  }

  function buildOfficialHeaderHtml(docTitle, docSubtitle, metaItems) {
    const now = fmtNowDateTime();
    const metas = Array.isArray(metaItems) ? metaItems : [];
    const metaHtml = metas.map(m => `<span><strong>${esc(m.label)}:</strong> ${esc(m.value)}</span>`).join('');
    return `
      <div class="pdf-doc-header">
        <div class="pdf-org-block">
          <div class="pdf-org-name">HỆ THỐNG TRUNG TÂM ĐÀO TẠO EDUVIET</div>
          <div class="pdf-org-dept">Phòng Quản trị Hệ thống &amp; Đào tạo</div>
          <div class="pdf-org-contact">Hệ thống Trung tâm Đào tạo EduViet</div>
        </div>
        <div class="pdf-national-block">
          <div class="pdf-national-title">CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM</div>
          <div class="pdf-national-motto">Độc lập - Tự do - Hạnh phúc</div>
        </div>
      </div>
      <div class="pdf-title-block">
        <h1 class="pdf-doc-title">${esc(docTitle)}</h1>
        ${docSubtitle ? `<p class="pdf-doc-subtitle">${esc(docSubtitle)}</p>` : ''}
        <div class="pdf-meta-bar">
          ${metaHtml}
          <span><strong>Ngày xuất:</strong> ${esc(now.full)}</span>
          <span><strong>Mã tài liệu:</strong> RPT-${esc(now.code)}</span>
        </div>
      </div>
    `;
  }

  function buildSignatureFooterHtml(leftRole = 'Người lập biểu', midRole = 'Kế toán / Kiểm duyệt', rightRole = 'Giám đốc trung tâm') {
    const now = fmtNowDateTime();
    return `
      <div class="pdf-signature-block">
        <div class="pdf-signature-date">${esc(now.vnDateLine)}</div>
        <div class="pdf-signature-grid">
          <div>
            <div class="pdf-sign-title">${esc(leftRole)}</div>
            <div class="pdf-sign-hint">(Ký và ghi rõ họ tên)</div>
            <div class="pdf-sign-space"></div>
          </div>
          <div>
            <div class="pdf-sign-title">${esc(midRole)}</div>
            <div class="pdf-sign-hint">(Ký và ghi rõ họ tên)</div>
            <div class="pdf-sign-space"></div>
          </div>
          <div>
            <div class="pdf-sign-title">${esc(rightRole)}</div>
            <div class="pdf-sign-hint">(Ký, đóng dấu và ghi rõ họ tên)</div>
            <div class="pdf-sign-space"></div>
          </div>
        </div>
      </div>
      <div class="pdf-doc-footer">
        <span>Tài liệu trích xuất từ Hệ thống Trung tâm Đào tạo EduViet</span>
        <span>Thời gian in: ${esc(now.full)}</span>
      </div>
    `;
  }

  function openPreview({ toolbarTitle, fileTitle, orientation = 'portrait', sectionToggles = [], bodyHtml }) {
    const overlay = ensureOverlay();
    currentFileTitle = fileTitle || 'Bao-cao-PDF';

    const titleEl = document.getElementById('admin-pdf-toolbar-title');
    if (titleEl) titleEl.textContent = toolbarTitle || 'Khung in ấn tài liệu Báo cáo PDF';

    const orientSel = document.getElementById('admin-pdf-orient-select');
    if (orientSel) orientSel.value = orientation;
    applyPageOrientation(orientation);

    const sheet = document.getElementById('admin-pdf-paper-sheet');
    sheet.innerHTML = bodyHtml;

    const togglesWrap = document.getElementById('admin-pdf-section-toggles');
    if (Array.isArray(sectionToggles) && sectionToggles.length > 0) {
      togglesWrap.style.display = 'flex';
      togglesWrap.innerHTML = sectionToggles.map(t => `
        <label>
          <input type="checkbox" data-pdf-toggle-section="${esc(t.key)}" checked>
          <span>${esc(t.label)}</span>
        </label>
      `).join('');
      togglesWrap.querySelectorAll('input[data-pdf-toggle-section]').forEach(cb => {
        cb.addEventListener('change', () => {
          const key = cb.getAttribute('data-pdf-toggle-section');
          const sec = sheet.querySelector(`[data-pdf-section="${key}"]`);
          if (sec) sec.classList.toggle('pdf-hidden-section', !cb.checked);
        });
      });
    } else {
      togglesWrap.style.display = 'none';
      togglesWrap.innerHTML = '';
    }

    overlay.classList.add('open');
    const viewport = document.getElementById('admin-pdf-viewport');
    if (viewport) viewport.scrollTop = 0;
  }

  function openOperationalReport(data) {
    if (!data) return;
    const kpi = data.kpi || {};
    const periodText = data.selectedQuarter > 0
      ? `Quý ${data.selectedQuarter} / Năm ${data.selectedYear}`
      : `Cả năm ${data.selectedYear}`;
    const fileSlug = data.selectedQuarter > 0
      ? `bao-cao-van-hanh-Quy-${data.selectedQuarter}-${data.selectedYear}`
      : `bao-cao-van-hanh-Nam-${data.selectedYear}`;

    const monthly = Array.isArray(data.monthlyTrend) ? data.monthlyTrend : [];
    const courses = Array.isArray(data.courseBreakdown) ? data.courseBreakdown : [];
    const subjects = Array.isArray(data.subjectBreakdown) ? data.subjectBreakdown : [];
    const teachers = Array.isArray(data.teacherBreakdown) ? data.teacherBreakdown : [];

    const maxMonthRev = Math.max(1, ...monthly.map(m => Number(m.revenue) || 0));
    const monthlyTotalEnroll = monthly.reduce((s, m) => s + (Number(m.enrollments) || 0), 0);
    const monthlyTotalComp = monthly.reduce((s, m) => s + (Number(m.completed) || 0), 0);
    const monthlyTotalRev = monthly.reduce((s, m) => s + (Number(m.revenue) || 0), 0);

    const growthText = (kpi.revenueGrowthPercent !== null && kpi.revenueGrowthPercent !== undefined)
      ? `${kpi.revenueGrowthPercent >= 0 ? '+' : ''}${kpi.revenueGrowthPercent}% so với kỳ trước`
      : `Từ ${kpi.validEnrollmentCount ?? 0} lượt ghi danh hợp lệ`;

    const kpiHtml = `
      <div class="pdf-section" data-pdf-section="kpi">
        <h2 class="pdf-section-heading">I. Tổng quan chỉ số vận hành (KPI)</h2>
        <div class="pdf-kpi-grid">
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Tổng doanh thu kỳ</div>
            <div class="pdf-kpi-value">${esc(fmtCurrency(kpi.periodRevenue))}</div>
            <div class="pdf-kpi-note">${esc(growthText)}</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Tỷ lệ hoàn thành</div>
            <div class="pdf-kpi-value">${esc(kpi.completionRate ?? 0)}%</div>
            <div class="pdf-kpi-note">${esc(kpi.completedCount ?? 0)} / ${esc(kpi.validEnrollmentCount ?? 0)} lượt ghi danh</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Tái đăng ký (Retention)</div>
            <div class="pdf-kpi-value">${esc(kpi.retentionRate ?? 0)}%</div>
            <div class="pdf-kpi-note">${esc(kpi.returningStudents ?? 0)} / ${esc(kpi.totalEnrolledStudents ?? 0)} HV học ≥ 2 lớp</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Quy mô &amp; Đánh giá</div>
            <div class="pdf-kpi-value">${esc(kpi.activeStudents ?? 0)} HV • ★ ${esc(kpi.overallRating ?? 0)}</div>
            <div class="pdf-kpi-note">${esc(kpi.openClasses ?? 0)} lớp mở • ${esc(kpi.totalReviewCount ?? 0)} đánh giá</div>
          </div>
        </div>
      </div>
    `;

    const monthlyRowsHtml = monthly.length === 0
      ? '<tr><td colspan="5" class="center">Không có dữ liệu theo tháng trong kỳ này.</td></tr>'
      : monthly.map(m => {
          const rev = Number(m.revenue) || 0;
          const pct = Math.round((rev / maxMonthRev) * 100);
          return `
            <tr>
              <td class="center"><strong>${esc(m.label)}</strong></td>
              <td class="num">${esc(m.enrollments ?? 0)}</td>
              <td class="num">${esc(m.completed ?? 0)}</td>
              <td>
                <div class="pdf-mini-bar-wrap">
                  <div class="pdf-mini-bar-track"><div class="pdf-mini-bar-fill" style="width:${rev > 0 ? Math.max(4, pct) : 0}%;"></div></div>
                </div>
              </td>
              <td class="num"><strong>${esc(fmtCurrency(rev))}</strong></td>
            </tr>
          `;
        }).join('');

    const monthlyHtml = `
      <div class="pdf-section" data-pdf-section="monthly">
        <h2 class="pdf-section-heading">II. Xu hướng doanh thu &amp; lượt ghi danh theo tháng</h2>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 75px;">Tháng</th>
              <th class="num" style="width: 110px;">Lượt ghi danh</th>
              <th class="num" style="width: 110px;">Hoàn thành</th>
              <th>Biểu đồ tỷ lệ</th>
              <th class="num" style="width: 140px;">Doanh thu (VNĐ)</th>
            </tr>
          </thead>
          <tbody>${monthlyRowsHtml}</tbody>
          <tfoot>
            <tr>
              <td class="center">Tổng</td>
              <td class="num">${monthlyTotalEnroll}</td>
              <td class="num">${monthlyTotalComp}</td>
              <td></td>
              <td class="num">${esc(fmtCurrency(monthlyTotalRev))}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    const cTotClasses = courses.reduce((s, x) => s + (Number(x.classCount) || 0), 0);
    const cTotEnroll = courses.reduce((s, x) => s + (Number(x.enrollmentCount) || 0), 0);
    const cTotComp = courses.reduce((s, x) => s + (Number(x.completedCount) || 0), 0);
    const cTotRev = courses.reduce((s, x) => s + (Number(x.revenue) || 0), 0);
    const cTotRate = cTotEnroll > 0 ? Math.round((cTotComp * 1000) / cTotEnroll) / 10 : 0;

    const coursesHtml = `
      <div class="pdf-section" data-pdf-section="courses">
        <h2 class="pdf-section-heading">III. Hiệu quả tuyển sinh &amp; doanh thu theo Môn học (${courses.length} môn)</h2>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 36px;">STT</th>
              <th>Môn học</th>
              <th>Khóa học</th>
              <th class="num" style="width: 58px;">Số lớp</th>
              <th class="num" style="width: 70px;">Ghi danh</th>
              <th class="num" style="width: 92px;">Hoàn thành</th>
              <th class="center" style="width: 62px;">Đánh giá</th>
              <th class="num" style="width: 122px;">Doanh thu</th>
            </tr>
          </thead>
          <tbody>
            ${courses.length === 0
              ? '<tr><td colspan="8" class="center">Chưa có dữ liệu môn học.</td></tr>'
              : courses.map((c, idx) => `
                  <tr>
                    <td class="center">${idx + 1}</td>
                    <td><strong>${esc(c.courseTitle)}</strong></td>
                    <td>${esc(c.subjectName)}</td>
                    <td class="num">${esc(c.classCount ?? 0)}</td>
                    <td class="num">${esc(c.enrollmentCount ?? 0)}</td>
                    <td class="num">${esc(c.completedCount ?? 0)} (${esc(c.completionRate ?? 0)}%)</td>
                    <td class="center">${c.averageRating != null ? `★ ${esc(c.averageRating)}` : '--'}</td>
                    <td class="num"><strong>${esc(fmtCurrency(c.revenue))}</strong></td>
                  </tr>
                `).join('')}
          </tbody>
          <tfoot>
            <tr>
              <td colspan="3">Tổng cộng đối soát (${courses.length} môn học)</td>
              <td class="num">${cTotClasses}</td>
              <td class="num">${cTotEnroll}</td>
              <td class="num">${cTotComp} (${cTotRate}%)</td>
              <td class="center">--</td>
              <td class="num">${esc(fmtCurrency(cTotRev))}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    const sTotCourses = subjects.reduce((s, x) => s + (Number(x.courseCount) || 0), 0);
    const sTotClasses = subjects.reduce((s, x) => s + (Number(x.classCount) || 0), 0);
    const sTotEnroll = subjects.reduce((s, x) => s + (Number(x.enrollmentCount) || 0), 0);
    const sTotComp = subjects.reduce((s, x) => s + (Number(x.completedCount) || 0), 0);
    const sTotRev = subjects.reduce((s, x) => s + (Number(x.revenue) || 0), 0);
    const sTotRate = sTotEnroll > 0 ? Math.round((sTotComp * 1000) / sTotEnroll) / 10 : 0;

    const subjectsHtml = `
      <div class="pdf-section" data-pdf-section="subjects">
        <h2 class="pdf-section-heading">IV. Thống kê doanh thu theo Khóa học (${subjects.length} khóa)</h2>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 36px;">STT</th>
              <th>Khóa học</th>
              <th class="num" style="width: 85px;">Môn / Lớp</th>
              <th class="num" style="width: 75px;">Ghi danh</th>
              <th class="num" style="width: 95px;">Hoàn thành</th>
              <th class="num" style="width: 82px;">Tỷ trọng</th>
              <th class="num" style="width: 126px;">Doanh thu</th>
            </tr>
          </thead>
          <tbody>
            ${subjects.length === 0
              ? '<tr><td colspan="7" class="center">Chưa có dữ liệu khóa học.</td></tr>'
              : subjects.map((s, idx) => `
                  <tr>
                    <td class="center">${idx + 1}</td>
                    <td><strong>${esc(s.subjectName)}</strong>${s.isActive === false ? ' (Tạm ẩn)' : ''}</td>
                    <td class="num">${esc(s.courseCount ?? 0)} môn / ${esc(s.classCount ?? 0)} lớp</td>
                    <td class="num">${esc(s.enrollmentCount ?? 0)}</td>
                    <td class="num">${esc(s.completedCount ?? 0)} (${esc(s.completionRate ?? 0)}%)</td>
                    <td class="num">${esc(s.revenueSharePercent ?? 0)}%</td>
                    <td class="num"><strong>${esc(fmtCurrency(s.revenue))}</strong></td>
                  </tr>
                `).join('')}
          </tbody>
          <tfoot>
            <tr>
              <td colspan="2">Tổng cộng đối soát (${subjects.length} khóa học)</td>
              <td class="num">${sTotCourses} môn / ${sTotClasses} lớp</td>
              <td class="num">${sTotEnroll}</td>
              <td class="num">${sTotComp} (${sTotRate}%)</td>
              <td class="num">100%</td>
              <td class="num">${esc(fmtCurrency(sTotRev))}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    const tTotMain = teachers.reduce((s, x) => s + (Number(x.mainClassCount) || 0), 0);
    const tTotAssigned = teachers.reduce((s, x) => s + (Number(x.assignedClassCount) || 0), 0);
    const tTotEnroll = teachers.reduce((s, x) => s + (Number(x.enrollmentCount) || 0), 0);
    const tTotComp = teachers.reduce((s, x) => s + (Number(x.completedCount) || 0), 0);
    const tTotRev = teachers.reduce((s, x) => s + (Number(x.revenue) || 0), 0);
    const tTotRate = tTotEnroll > 0 ? Math.round((tTotComp * 1000) / tTotEnroll) / 10 : 0;

    const teachersHtml = `
      <div class="pdf-section" data-pdf-section="teachers">
        <h2 class="pdf-section-heading">V. Thống kê doanh thu phân bổ theo Giảng viên (${teachers.length} dòng)</h2>
        <div class="pdf-note-box">
          <strong>Nguyên tắc đối soát:</strong> Doanh thu từng lớp học được phân bổ cho giảng viên chính đứng lớp (chia đều nếu nhiều GV chính; lớp chưa phân công GV được tách dòng riêng để khớp 100% tổng doanh thu kỳ).
        </div>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 36px;">STT</th>
              <th>Giảng viên</th>
              <th>Trình độ</th>
              <th class="center" style="width: 82px;">Lớp chính / Tổng</th>
              <th class="num" style="width: 68px;">Học viên</th>
              <th class="num" style="width: 90px;">Hoàn thành</th>
              <th class="num" style="width: 72px;">Tỷ trọng</th>
              <th class="num" style="width: 122px;">Doanh thu</th>
            </tr>
          </thead>
          <tbody>
            ${teachers.length === 0
              ? '<tr><td colspan="8" class="center">Chưa có dữ liệu giảng viên.</td></tr>'
              : teachers.map((t, idx) => `
                  <tr>
                    <td class="center">${idx + 1}</td>
                    <td><strong>${esc(t.teacherName)}</strong></td>
                    <td>${esc(t.qualification || '--')}</td>
                    <td class="center">${esc(t.mainClassCount ?? 0)} / ${esc(t.assignedClassCount ?? 0)}</td>
                    <td class="num">${esc(t.enrollmentCount ?? 0)}</td>
                    <td class="num">${esc(t.completedCount ?? 0)} (${esc(t.completionRate ?? 0)}%)</td>
                    <td class="num">${esc(t.revenueSharePercent ?? 0)}%</td>
                    <td class="num"><strong>${esc(fmtCurrency(t.revenue))}</strong></td>
                  </tr>
                `).join('')}
          </tbody>
          <tfoot>
            <tr>
              <td colspan="3">Tổng cộng đối soát (${teachers.length} dòng)</td>
              <td class="center">${tTotMain} / ${tTotAssigned}</td>
              <td class="num">${tTotEnroll}</td>
              <td class="num">${tTotComp} (${tTotRate}%)</td>
              <td class="num">100%</td>
              <td class="num">${esc(fmtCurrency(tTotRev))}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    const headerHtml = buildOfficialHeaderHtml(
      'BÁO CÁO THỐNG KÊ VẬN HÀNH & DOANH THU',
      `Kỳ báo cáo: ${periodText}`,
      [
        { label: 'Phạm vi', value: periodText },
        { label: 'Đơn vị tính', value: 'Việt Nam Đồng (VNĐ)' }
      ]
    );

    openPreview({
      toolbarTitle: `In / Xuất báo cáo PDF — ${periodText}`,
      fileTitle: fileSlug,
      orientation: 'portrait',
      sectionToggles: [
        { key: 'kpi', label: 'KPI Tổng quan' },
        { key: 'monthly', label: 'Theo tháng' },
        { key: 'courses', label: 'Môn học' },
        { key: 'subjects', label: 'Khóa học' },
        { key: 'teachers', label: 'Giảng viên' }
      ],
      bodyHtml: headerHtml + kpiHtml + monthlyHtml + coursesHtml + subjectsHtml + teachersHtml + buildSignatureFooterHtml()
    });
  }

  function formatEnrollStatus(st) {
    switch ((st || '').toLowerCase()) {
      case 'active': return 'Đang học';
      case 'completed': return 'Hoàn thành';
      case 'cancelled': return 'Đã hủy';
      default: return st || '--';
    }
  }

  function formatPayStatus(st) {
    switch ((st || '').toLowerCase()) {
      case 'completed': return 'Đã thanh toán';
      case 'pending': return 'Chờ xác nhận';
      case 'failed': return 'Thất bại / Hủy';
      case 'refunded': return 'Đã hoàn tiền';
      default: return 'Chưa đóng';
    }
  }

  function formatPayMethod(m) {
    switch ((m || '').toLowerCase()) {
      case 'bank_transfer': return 'Chuyển khoản';
      case 'vnpay': return 'VNPay';
      case 'momo': return 'MoMo';
      case 'cash': return 'Tiền mặt';
      default: return '--';
    }
  }

  function openEnrollmentsReport({ items = [], paymentStats = {}, filterSummary = 'Tất cả hồ sơ ghi danh' }) {
    const list = Array.isArray(items) ? items : [];
    const now = fmtNowDateTime();
    const totalFee = list.reduce((sum, x) => {
      const isCancelled = (x.status || '').toLowerCase() === 'cancelled' || (x.classStatus || '').toLowerCase() === 'cancelled';
      if (isCancelled) return sum;
      if ((x.paymentStatus || '').toLowerCase() === 'completed') return sum + (Number(x.paidAmount) || 0);
      return sum + (Number(x.price) || 0);
    }, 0);
    const totalPaid = list.reduce((sum, x) => {
      return sum + ((x.paymentStatus || '').toLowerCase() === 'completed' ? (Number(x.paidAmount) || 0) : 0);
    }, 0);

    const headerHtml = buildOfficialHeaderHtml(
      'BÁO CÁO DANH SÁCH HỌC VIÊN GHI DANH & HỌC PHÍ',
      `Bộ lọc áp dụng: ${filterSummary}`,
      [
        { label: 'Tổng bản ghi', value: `${list.length} hồ sơ` },
        { label: 'Tổng thực thu (trong danh sách)', value: fmtCurrency(totalPaid) }
      ]
    );

    const kpiHtml = `
      <div class="pdf-section" data-pdf-section="kpi">
        <h2 class="pdf-section-heading">I. Tóm tắt tình hình ghi danh &amp; thu học phí</h2>
        <div class="pdf-kpi-grid">
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Số lượt ghi danh</div>
            <div class="pdf-kpi-value">${list.length} lượt</div>
            <div class="pdf-kpi-note">Theo bộ lọc hiện tại</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Tổng tiền thực thu</div>
            <div class="pdf-kpi-value">${esc(fmtCurrency(totalPaid))}</div>
            <div class="pdf-kpi-note">Toàn hệ thống: ${esc(fmtCurrency(paymentStats.totalCollectedAmount || 0))}</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Hồ sơ đã thanh toán</div>
            <div class="pdf-kpi-value">${list.filter(x => (x.paymentStatus || '').toLowerCase() === 'completed').length} hồ sơ</div>
            <div class="pdf-kpi-note">Chờ duyệt: ${esc(paymentStats.pendingPaymentCount ?? 0)} giao dịch</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Chưa đóng học phí</div>
            <div class="pdf-kpi-value">${list.filter(x => (x.paymentStatus || '').toLowerCase() !== 'completed' && (x.status || '').toLowerCase() !== 'cancelled').length} hồ sơ</div>
            <div class="pdf-kpi-note">Tổng học phí danh sách: ${esc(fmtCurrency(totalFee))}</div>
          </div>
        </div>
      </div>
    `;

    const rowsHtml = list.length === 0
      ? '<tr><td colspan="10" class="center">Không có hồ sơ ghi danh nào phù hợp bộ lọc.</td></tr>'
      : list.map((x, idx) => {
          const isCancelled = (x.status || '').toLowerCase() === 'cancelled' || (x.classStatus || '').toLowerCase() === 'cancelled';
          const fee = isCancelled
            ? 0
            : ((x.paymentStatus || '').toLowerCase() === 'completed' ? (Number(x.paidAmount) || 0) : (Number(x.price) || 0));
          return `
            <tr>
              <td class="center">${idx + 1}</td>
              <td><strong>${esc(x.studentName)}</strong></td>
              <td>${esc(x.studentEmail)}</td>
              <td class="center">${esc(x.classCode)}</td>
              <td>${esc(x.className)}</td>
              <td class="center">${esc(fmtDate(x.enrolledAt))}</td>
              <td class="num"><strong>${esc(fmtCurrency(fee))}</strong></td>
              <td class="center">${esc(formatEnrollStatus(x.status))}</td>
              <td class="center">${esc(formatPayStatus(x.paymentStatus))}</td>
              <td>${esc(formatPayMethod(x.paymentMethod))}${x.transactionCode ? `<div style="font-size:10px;color:#64748B;">${esc(x.transactionCode)}</div>` : ''}</td>
            </tr>
          `;
        }).join('');

    const tableHtml = `
      <div class="pdf-section" data-pdf-section="list">
        <h2 class="pdf-section-heading">II. Danh sách chi tiết học viên ghi danh</h2>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 34px;">STT</th>
              <th>Học viên</th>
              <th>Email</th>
              <th class="center" style="width: 78px;">Mã lớp</th>
              <th>Tên lớp</th>
              <th class="center" style="width: 78px;">Ngày ĐK</th>
              <th class="num" style="width: 105px;">Học phí</th>
              <th class="center" style="width: 76px;">Trạng thái</th>
              <th class="center" style="width: 88px;">Thanh toán</th>
              <th style="width: 115px;">PT / Mã GD</th>
            </tr>
          </thead>
          <tbody>${rowsHtml}</tbody>
          <tfoot>
            <tr>
              <td colspan="6">Tổng cộng (${list.length} hồ sơ ghi danh)</td>
              <td class="num">${esc(fmtCurrency(totalFee))}</td>
              <td colspan="3">Thực thu: ${esc(fmtCurrency(totalPaid))}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    openPreview({
      toolbarTitle: 'In / Xuất báo cáo PDF — Danh sách Học viên & Học phí',
      fileTitle: `bao-cao-ghi-danh-${now.code.slice(0, 8)}`,
      orientation: 'landscape',
      sectionToggles: [
        { key: 'kpi', label: 'Tóm tắt KPI' },
        { key: 'list', label: 'Danh sách chi tiết' }
      ],
      bodyHtml: headerHtml + kpiHtml + tableHtml + buildSignatureFooterHtml('Nhân viên ghi danh', 'Kế toán thu ngân', 'Giám đốc trung tâm')
    });
  }

  function openClassGradebookReport(detail) {
    if (!detail || !detail.classInfo) return;
    const info = detail.classInfo;
    const students = Array.isArray(detail.students) ? detail.students : [];
    const schedules = Array.isArray(detail.schedules) ? detail.schedules : [];
    const schedSummary = schedules.length > 0
      ? schedules.map(s => `${s.dayLabel} (${s.timeRange} - ${s.classroomName})`).join('; ')
      : 'Chưa xếp lịch cố định';

    const headerHtml = buildOfficialHeaderHtml(
      `BẢNG ĐIỂM & CHUYÊN CẦN LỚP ${info.classCode || ''}`,
      `${info.className || ''} — Môn: ${info.courseTitle || '--'}`,
      [
        { label: 'Giảng viên chính', value: info.teacherName || 'Chưa phân công' },
        { label: 'Thời gian học', value: `${fmtDate(info.startDate)} → ${fmtDate(info.endDate)}` },
        { label: 'Học phí', value: fmtCurrency(info.price) }
      ]
    );

    const kpiHtml = `
      <div class="pdf-section" data-pdf-section="kpi">
        <h2 class="pdf-section-heading">I. Thông tin chung lớp học</h2>
        <div class="pdf-note-box">
          <strong>Lịch học hàng tuần:</strong> ${esc(schedSummary)}
        </div>
        <div class="pdf-kpi-grid">
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Sĩ số hiện tại</div>
            <div class="pdf-kpi-value">${esc(info.activeStudents ?? 0)} / ${esc(info.maxStudents ?? 0)} HV</div>
            <div class="pdf-kpi-note">Tổng hồ sơ: ${students.length}</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Tổng số bài học</div>
            <div class="pdf-kpi-value">${esc(info.totalLessons ?? 0)} bài</div>
            <div class="pdf-kpi-note">Chương trình môn ${esc(info.courseTitle || '')}</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Chuyên cần trung bình</div>
            <div class="pdf-kpi-value">${esc(info.averageAttendance ?? 0)}%</div>
            <div class="pdf-kpi-note">Tính trên học viên lớp</div>
          </div>
          <div class="pdf-kpi-box">
            <div class="pdf-kpi-label">Điểm TB kiểm tra</div>
            <div class="pdf-kpi-value">${info.averageMidtermScore != null ? esc(info.averageMidtermScore) : 'Chưa có'}</div>
            <div class="pdf-kpi-note">Điểm cao nhất các bài thi</div>
          </div>
        </div>
      </div>
    `;

    const totalAppliedFee = students.reduce((sum, st) => {
      return sum + ((st.status || '').toLowerCase() === 'cancelled' ? 0 : (Number(info.price) || 0));
    }, 0);

    const rowsHtml = students.length === 0
      ? '<tr><td colspan="9" class="center">Lớp học này chưa có học viên ghi danh.</td></tr>'
      : students.map((st, idx) => {
          const fee = (st.status || '').toLowerCase() === 'cancelled' ? 0 : (Number(info.price) || 0);
          return `
            <tr>
              <td class="center">${idx + 1}</td>
              <td><strong>${esc(st.fullName)}</strong></td>
              <td>${esc(st.email)}</td>
              <td class="center">${esc(fmtDate(st.enrolledAt))}</td>
              <td class="num">${esc(fmtCurrency(fee))}</td>
              <td class="center">${esc(formatEnrollStatus(st.status))}</td>
              <td class="center">${esc(st.completedLessons ?? 0)} / ${esc(st.totalLessons ?? 0)} bài</td>
              <td class="num">${esc(st.attendancePercent ?? 0)}%</td>
              <td class="num"><strong>${st.midtermScore != null ? esc(st.midtermScore) : '--'}</strong></td>
            </tr>
          `;
        }).join('');

    const tableHtml = `
      <div class="pdf-section" data-pdf-section="students">
        <h2 class="pdf-section-heading">II. Danh sách học viên, chuyên cần &amp; kết quả học tập</h2>
        <table class="pdf-table">
          <thead>
            <tr>
              <th class="center" style="width: 36px;">STT</th>
              <th>Họ và tên</th>
              <th>Email</th>
              <th class="center" style="width: 82px;">Ngày ĐK</th>
              <th class="num" style="width: 105px;">Học phí áp dụng</th>
              <th class="center" style="width: 84px;">Trạng thái</th>
              <th class="center" style="width: 90px;">Tiến độ bài</th>
              <th class="num" style="width: 85px;">Chuyên cần</th>
              <th class="num" style="width: 82px;">Điểm cao nhất</th>
            </tr>
          </thead>
          <tbody>${rowsHtml}</tbody>
          <tfoot>
            <tr>
              <td colspan="4">Tổng cộng (${students.length} học viên)</td>
              <td class="num">${esc(fmtCurrency(totalAppliedFee))}</td>
              <td colspan="2"></td>
              <td class="num">${esc(info.averageAttendance ?? 0)}%</td>
              <td class="num">${info.averageMidtermScore != null ? esc(info.averageMidtermScore) : '--'}</td>
            </tr>
          </tfoot>
        </table>
      </div>
    `;

    openPreview({
      toolbarTitle: `In / Xuất báo cáo PDF — Bảng điểm lớp ${info.classCode || ''}`,
      fileTitle: `bang-diem-chuyen-can-${(info.classCode || 'lop').replace(/[^a-zA-Z0-9_-]/g, '-')}`,
      orientation: 'landscape',
      sectionToggles: [
        { key: 'kpi', label: 'Thông tin lớp' },
        { key: 'students', label: 'Bảng điểm học viên' }
      ],
      bodyHtml: headerHtml + kpiHtml + tableHtml + buildSignatureFooterHtml('Giảng viên phụ trách', 'Phòng Đào tạo', 'Giám đốc trung tâm')
    });
  }

  window.AdminPdfReport = {
    openOperationalReport,
    openEnrollmentsReport,
    openClassGradebookReport
  };
})();
