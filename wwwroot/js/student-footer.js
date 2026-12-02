/**
 * Shared Footer Component cho toàn bộ phân hệ Học sinh (Cổng học sinh).
 * Chỉ cần chỉnh sửa tại file này để thay đổi đồng bộ cho tất cả các trang trong Areas/Student/Views.
 */
(function () {
  'use strict';

  const FOOTER_CONTENT = '© 2026 Hệ Thống Trung Tâm Dạy Học.';
  const FOOTER_STYLE = 'margin-top: auto; border-top: 1px solid var(--border-color); background: white; padding: 1.5rem; text-align: center; font-size: 0.8125rem; color: var(--text-muted);';

  function renderStudentSharedFooter() {
    const footerEl = document.getElementById('student-shared-footer') || document.querySelector('body > footer');
    if (!footerEl) return;
    footerEl.id = 'student-shared-footer';
    footerEl.setAttribute('style', FOOTER_STYLE);
    footerEl.innerHTML = FOOTER_CONTENT;
  }

  renderStudentSharedFooter();
  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', renderStudentSharedFooter);
  }
})();
