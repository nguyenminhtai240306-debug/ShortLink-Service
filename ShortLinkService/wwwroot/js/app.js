/**
 * ShortLink Service — Frontend Application
 * Mặc định kết nối trực tiếp tới ASP.NET Core 8 Web API (SQL Server).
 * Hỗ trợ chuyển sang chế độ Demo (LocalStorage) trong phần Cấu hình API.
 */

const STORAGE_KEY_LINKS = 'shortlink_service_links_v2';
const STORAGE_KEY_CONFIG = 'shortlink_service_config_v2';

function getDefaultApiBaseUrl() {
  if (window.location.protocol === 'http:' || window.location.protocol === 'https:') {
    return `${window.location.origin}/api`;
  }
  return 'http://localhost:5022/api';
}

let appConfig = {
  baseUrl: getDefaultApiBaseUrl(),
  demoMode: false,
};

let authState = {
  user: null,
};
let adminOnlyMine = false;

let links = [];
let summaryData = null;
let pagination = {
  page: 1,
  pageSize: 10,
  totalItems: 0,
  totalPages: 1,
};
let searchDebounceTimer = null;
let aliasCheckTimer = null;
let aliasCheckSeq = 0;
let editAliasCheckTimer = null;
let editAliasCheckSeq = 0;
const RESERVED_CODES = new Set(['api', 'swagger', 'health', 'metrics', 'admin', 'index', 'index.html', 'favicon.ico']);
let currentAnalyticsLinkId = null;
let currentDeleteLinkId = null;
let lastCreatedLinkId = null;
let clicksChartInstance = null;

function getApiRoot() {
  return appConfig.baseUrl.replace(/\/$/, '');
}

function getServerOrigin() {
  try {
    return new URL(getApiRoot()).origin;
  } catch {
    return window.location.origin || 'http://localhost:5022';
  }
}

function getDisplayHost() {
  try {
    return new URL(getServerOrigin()).host;
  } catch {
    return 'localhost:5022';
  }
}

function getShortUrl(item) {
  if (!appConfig.demoMode && item.shortUrl) {
    return item.shortUrl;
  }
  return `${getServerOrigin()}/${item.shortCode}`;
}

function findLinkById(id) {
  return links.find((l) => String(l.id) === String(id));
}

// Dữ liệu mẫu dùng khi bật chế độ Demo (LocalStorage)
function getDefaultSampleLinks() {
  const now = Date.now();
  const dayMs = 86400000;
  return [
    {
      id: 'demo-1',
      shortCode: 'khuyen-mai-2026',
      originalUrl: 'https://shop.example.vn/chuong-trinh-khuyen-mai-cuoi-nam',
      title: 'Chiến dịch Sale cuối năm 2026',
      clicks: 1284,
      isActive: true,
      createdAt: new Date(now - 5 * dayMs).toISOString(),
      expiresAt: '2026-12-31',
      dailyClicks: [120, 185, 210, 190, 245, 174, 160],
    },
    {
      id: 'demo-2',
      shortCode: 'aspnet-core-8',
      originalUrl: 'https://learn.microsoft.com/vi-vn/aspnet/core/web-api/?view=aspnetcore-8.0',
      title: 'Tài liệu ASP.NET Core 8 Web API',
      clicks: 842,
      isActive: true,
      createdAt: new Date(now - 3 * dayMs).toISOString(),
      expiresAt: null,
      dailyClicks: [95, 110, 140, 132, 115, 128, 122],
    },
  ];
}

// ==================== TIỆN ÍCH CHUNG ====================

function generateRandomCode(length = 6) {
  const chars = 'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789';
  let result = '';
  for (let i = 0; i < length; i++) {
    result += chars.charAt(Math.floor(Math.random() * chars.length));
  }
  return result;
}

function isValidHttpUrl(str) {
  try {
    const url = new URL(str.trim());
    return url.protocol === 'http:' || url.protocol === 'https:';
  } catch {
    return false;
  }
}

function formatDateVN(isoString) {
  if (!isoString) return '—';
  const d = new Date(isoString);
  if (isNaN(d.getTime())) return '—';
  return d.toLocaleDateString('vi-VN', {
    day: '2-digit',
    month: '2-digit',
    year: 'numeric',
  });
}

function toDateInputValue(isoString) {
  if (!isoString) return '';
  return String(isoString).slice(0, 10);
}

function getLast7DaysLabels() {
  const labels = [];
  const today = new Date();
  for (let i = 6; i >= 0; i--) {
    const d = new Date(today);
    d.setDate(today.getDate() - i);
    labels.push(d.toLocaleDateString('vi-VN', { day: '2-digit', month: '2-digit' }));
  }
  return labels;
}

async function extractApiErrorPayload(res, fallbackMsg) {
  try {
    const data = await res.json();
    let message = fallbackMsg;
    if (data?.message) message = data.message;
    else if (data?.errors) {
      const firstKey = Object.keys(data.errors)[0];
      if (firstKey && Array.isArray(data.errors[firstKey]) && data.errors[firstKey][0]) {
        message = data.errors[firstKey][0];
      }
    } else if (data?.title) message = data.title;
    return { message, suggestedShortCode: data?.suggestedShortCode || null };
  } catch {
    return { message: fallbackMsg, suggestedShortCode: null };
  }
}

async function extractApiError(res, fallbackMsg) {
  const payload = await extractApiErrorPayload(res, fallbackMsg);
  return payload.message;
}

async function copyToClipboard(text) {
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      showToast('Đã sao chép liên kết vào bộ nhớ tạm!', 'success');
      return;
    }
  } catch {
    // Fallback bên dưới
  }

  const textarea = document.createElement('textarea');
  textarea.value = text;
  textarea.style.position = 'fixed';
  textarea.style.opacity = '0';
  document.body.appendChild(textarea);
  textarea.focus();
  textarea.select();
  try {
    document.execCommand('copy');
    showToast('Đã sao chép liên kết vào bộ nhớ tạm!', 'success');
  } catch {
    showToast('Không thể sao chép tự động. Vui lòng copy thủ công.', 'error');
  }
  document.body.removeChild(textarea);
}

function showToast(message, type = 'success') {
  const container = document.getElementById('toastContainer');
  const toast = document.createElement('div');

  const styles = {
    success: 'bg-slate-900 text-white border-slate-800',
    error: 'bg-rose-600 text-white border-rose-700',
    info: 'bg-indigo-600 text-white border-indigo-700',
  };

  const icons = {
    success: 'check-circle-2',
    error: 'alert-circle',
    info: 'info',
  };

  toast.className = `pointer-events-auto flex items-center gap-3 px-4 py-3 rounded-xl border shadow-lg text-sm font-medium animate-toast ${styles[type] || styles.success}`;
  toast.innerHTML = `
    <i data-lucide="${icons[type] || 'info'}" class="w-4 h-4 shrink-0"></i>
    <span class="flex-1">${escapeHtml(message)}</span>
  `;

  container.appendChild(toast);
  lucide.createIcons({ nodes: [toast] });

  setTimeout(() => {
    toast.style.opacity = '0';
    toast.style.transform = 'translateX(20px)';
    toast.style.transition = 'all 0.25s ease';
    setTimeout(() => toast.remove(), 250);
  }, 3200);
}

function escapeHtml(str) {
  return String(str ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#039;');
}

// ==================== LƯU TRỮ & ĐỒNG BỘ API ====================

function loadConfig() {
  try {
    const saved = localStorage.getItem(STORAGE_KEY_CONFIG);
    if (saved) {
      appConfig = { ...appConfig, ...JSON.parse(saved) };
    }
  } catch (e) {
    console.error('Lỗi đọc cấu hình:', e);
  }
  updateApiBadgeUI();
}

function saveConfig() {
  localStorage.setItem(STORAGE_KEY_CONFIG, JSON.stringify(appConfig));
  updateApiBadgeUI();
}

function updateApiBadgeUI() {
  const prefix = document.getElementById('aliasDomainPrefix');
  const swaggerLink = document.getElementById('swaggerLink');
  const testVisitBtnText = document.getElementById('testVisitBtnText');

  if (prefix) prefix.textContent = `${getDisplayHost()}/`;
  if (swaggerLink) swaggerLink.href = `${getServerOrigin()}/swagger`;
  if (testVisitBtnText) {
    testVisitBtnText.textContent = appConfig.demoMode ? 'Mô phỏng +1 lượt click' : 'Mở link (+1 click thật)';
  }
}

function saveLinksToLocal() {
  localStorage.setItem(STORAGE_KEY_LINKS, JSON.stringify(links));
}

// ==================== XÁC THỰC SESSION (COOKIE HTTPONLY - USER / ADMIN) ====================

async function loadAuthState() {
  // Dọn dữ liệu JWT cũ trong localStorage nếu có từ phiên bản trước
  try {
    localStorage.removeItem('shortlink_service_auth_v1');
  } catch {
    // Bỏ qua
  }

  if (appConfig.demoMode) {
    authState = { user: null };
    updateAuthUI();
    return;
  }

  try {
    const res = await fetch(`${getApiRoot()}/auth/me`, {
      credentials: 'include',
      headers: { Accept: 'application/json' },
    });
    if (res.ok) {
      const user = await res.json();
      authState = { user };
    } else {
      authState = { user: null };
    }
  } catch {
    authState = { user: null };
  }
  updateAuthUI();
}

function resetGuestQuickShortenUI() {
  const input = document.getElementById('guestOriginalUrlInput');
  const errEl = document.getElementById('guestUrlErrorMsg');
  const box = document.getElementById('guestResultBox');
  const shortAnchor = document.getElementById('guestResultShortUrl');
  const openBtn = document.getElementById('guestResultOpenBtn');
  const origEl = document.getElementById('guestResultOriginalUrl');
  const expEl = document.getElementById('guestResultExpiresAt');

  if (input) {
    input.value = '';
    input.classList.remove('border-rose-400');
  }
  if (errEl) {
    errEl.textContent = '';
    errEl.classList.add('hidden');
  }
  if (box) box.classList.add('hidden');
  if (shortAnchor) {
    shortAnchor.textContent = '';
    shortAnchor.href = '#';
  }
  if (openBtn) openBtn.href = '#';
  if (origEl) origEl.textContent = '';
  if (expEl) expEl.textContent = '';
}

let liveSummarySyncTimer = null;
let liveSummarySyncInFlight = false;

function startLiveSummarySync() {
  stopLiveSummarySync();
  if (appConfig.demoMode || !authState.user) return;

  liveSummarySyncTimer = setInterval(async () => {
    if (
      liveSummarySyncInFlight ||
      appConfig.demoMode ||
      !authState.user ||
      document.visibilityState !== 'visible'
    ) {
      return;
    }

    liveSummarySyncInFlight = true;
    try {
      const summaryParams = isAdminUser() && adminOnlyMine ? '?onlyMine=true' : '';
      const res = await authFetch(`${getApiRoot()}/links/summary${summaryParams}`, {
        headers: { Accept: 'application/json' },
      });
      if (!res.ok) return;

      const nextSummary = await res.json();
      const prev = summaryData;
      const changed =
        !prev ||
        prev.totalLinks !== nextSummary.totalLinks ||
        prev.totalClicks !== nextSummary.totalClicks ||
        prev.activeLinks !== nextSummary.activeLinks ||
        prev.pausedLinks !== nextSummary.pausedLinks ||
        prev.topLinkCode !== nextSummary.topLinkCode ||
        prev.topLinkClicks !== nextSummary.topLinkClicks;

      if (changed) {
        summaryData = nextSummary;
        renderKPIs();

        // Đồng bộ lại số lượt click của danh sách hiện tại nếu không đang gõ tìm kiếm
        const searchFocused = document.activeElement === document.getElementById('searchInput');
        if (!searchFocused && !searchDebounceTimer) {
          await loadLinks(true, false);
        }
      }
    } catch {
      // Bỏ qua lỗi mạng tạm thời trong quá trình đồng bộ nền
    } finally {
      liveSummarySyncInFlight = false;
    }
  }, 3000);
}

function stopLiveSummarySync() {
  if (liveSummarySyncTimer) {
    clearInterval(liveSummarySyncTimer);
    liveSummarySyncTimer = null;
  }
}

function saveAuthState(user) {
  authState = { user };
  resetGuestQuickShortenUI();
  updateAuthUI();
  startLiveSummarySync();
}

function clearAuthState(showExpiredMsg = false, customMsg = null) {
  stopLiveSummarySync();
  authState = { user: null };
  adminOnlyMine = false;
  links = [];
  summaryData = null;
  resetGuestQuickShortenUI();
  const createResultBox = document.getElementById('createResultBox');
  if (createResultBox) createResultBox.classList.add('hidden');
  updateAuthUI();
  if (showExpiredMsg) {
    showToast(customMsg || 'Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại!', 'error');
  }
}

function isAdminUser() {
  return !appConfig.demoMode && authState.user?.role === 'Admin';
}

function updateAuthUI() {
  const guestControls = document.getElementById('authGuestControls');
  const userControls = document.getElementById('authUserControls');
  const authRequiredSection = document.getElementById('authRequiredSection');
  const appDashboard = document.getElementById('appDashboard');
  const adminUsersBtn = document.getElementById('openAdminUsersBtn');
  const swaggerLink = document.getElementById('swaggerLink');
  const adminScopeBar = document.getElementById('adminScopeBar');
  const tableTitle = document.getElementById('tableSectionTitle');

  if (appConfig.demoMode) {
    guestControls.classList.add('hidden');
    userControls.classList.add('hidden');
    userControls.classList.remove('flex');
    authRequiredSection.classList.add('hidden');
    appDashboard.classList.remove('hidden');
    adminScopeBar.classList.add('hidden');
    if (adminUsersBtn) adminUsersBtn.classList.add('hidden');
    if (swaggerLink) swaggerLink.classList.add('hidden');
    tableTitle.textContent = 'Danh sách liên kết (Chế độ Demo)';
    return;
  }

  if (authState.user) {
    guestControls.classList.add('hidden');
    userControls.classList.remove('hidden');
    userControls.classList.add('flex');
    authRequiredSection.classList.add('hidden');
    appDashboard.classList.remove('hidden');

    document.getElementById('headerUsername').textContent = `@${authState.user.username}`;
    const roleBadge = document.getElementById('headerRoleBadge');
    if (authState.user.role === 'Admin') {
      roleBadge.textContent = 'Admin';
      roleBadge.className = 'px-2 py-0.5 rounded-full text-[10px] font-bold uppercase tracking-wide bg-purple-100 text-purple-700';
      adminUsersBtn.classList.remove('hidden');
      if (swaggerLink) swaggerLink.classList.remove('hidden');
      adminScopeBar.classList.remove('hidden');
      tableTitle.textContent = adminOnlyMine ? 'Liên kết của tôi (Admin)' : 'Quản lý URL của các User';
    } else {
      roleBadge.textContent = '';
      roleBadge.className = 'hidden';
      adminUsersBtn.classList.add('hidden');
      if (swaggerLink) swaggerLink.classList.add('hidden');
      adminScopeBar.classList.add('hidden');
      tableTitle.textContent = `Liên kết của tôi (@${authState.user.username})`;
    }
  } else {
    guestControls.classList.remove('hidden');
    userControls.classList.add('hidden');
    userControls.classList.remove('flex');
    authRequiredSection.classList.remove('hidden');
    appDashboard.classList.add('hidden');
    adminScopeBar.classList.add('hidden');
    if (adminUsersBtn) adminUsersBtn.classList.add('hidden');
    if (swaggerLink) swaggerLink.classList.add('hidden');
  }
  lucide.createIcons();
}

async function authFetch(url, options = {}) {
  const headers = { ...(options.headers || {}) };
  const res = await fetch(url, {
    ...options,
    headers,
    credentials: 'include',
  });
  if (res.status === 401 && !appConfig.demoMode && authState.user) {
    let customMsg = null;
    try {
      const cloned = res.clone();
      const data = await cloned.json();
      if (data?.code === 'SESSION_REPLACED' && data?.message) {
        customMsg = data.message;
      }
    } catch {
      // Bỏ qua nếu không đọc được JSON
    }
    clearAuthState(true, customMsg);
  }
  return res;
}

function openAuthModal(tab = 'login') {
  switchAuthTab(tab);
  document.getElementById('loginErrorMsg').classList.add('hidden');
  document.getElementById('registerErrorMsg').classList.add('hidden');
  openModal('authModal');
  syncAuthRateLimitUI();
}

function switchAuthTab(tab) {
  const loginTab = document.getElementById('authTabLogin');
  const regTab = document.getElementById('authTabRegister');
  const loginForm = document.getElementById('loginForm');
  const regForm = document.getElementById('registerForm');

  if (tab === 'register') {
    regTab.className = 'px-4 py-1.5 rounded-lg bg-white text-indigo-700 shadow-sm transition';
    loginTab.className = 'px-4 py-1.5 rounded-lg text-slate-600 hover:text-slate-900 transition';
    loginForm.classList.add('hidden');
    regForm.classList.remove('hidden');
  } else {
    loginTab.className = 'px-4 py-1.5 rounded-lg bg-white text-indigo-700 shadow-sm transition';
    regTab.className = 'px-4 py-1.5 rounded-lg text-slate-600 hover:text-slate-900 transition';
    regForm.classList.add('hidden');
    loginForm.classList.remove('hidden');
  }
}

const adminUsersPagination = {
  page: 1,
  pageSize: 10,
  totalItems: 0,
  totalPages: 1,
  search: '',
};
let adminUsersSearchTimer = null;

async function openAdminUsersModal() {
  if (!isAdminUser()) return;
  adminUsersPagination.page = 1;
  adminUsersPagination.search = '';
  const searchInput = document.getElementById('adminUsersSearchInput');
  if (searchInput) searchInput.value = '';
  openModal('adminUsersModal');
  await loadAdminUsersPage(1);
}

async function loadAdminUsersPage(targetPage = 1) {
  if (!isAdminUser()) return;
  const tbody = document.getElementById('adminUsersTableBody');
  const totalBadge = document.getElementById('adminUsersTotalBadge');
  const bar = document.getElementById('adminUsersPaginationBar');

  tbody.innerHTML = '<tr><td colspan="5" class="py-8 text-center text-slate-400">Đang tải danh sách người dùng...</td></tr>';

  try {
    const params = new URLSearchParams({
      page: String(Math.max(1, targetPage)),
      pageSize: String(adminUsersPagination.pageSize),
    });
    if (adminUsersPagination.search) {
      params.set('search', adminUsersPagination.search);
    }

    const res = await authFetch(`${getApiRoot()}/auth/users/paged?${params.toString()}`, {
      headers: { Accept: 'application/json' },
    });
    if (!res.ok) {
      tbody.innerHTML = '<tr><td colspan="5" class="py-8 text-center text-rose-500">Không thể tải danh sách người dùng.</td></tr>';
      bar.classList.add('hidden');
      return;
    }

    const data = await res.json();
    const users = Array.isArray(data.items) ? data.items : [];
    adminUsersPagination.page = data.page || 1;
    adminUsersPagination.pageSize = data.pageSize || 10;
    adminUsersPagination.totalItems = data.totalItems ?? users.length;
    adminUsersPagination.totalPages = data.totalPages || 1;

    if (totalBadge) {
      totalBadge.textContent = `${adminUsersPagination.totalItems.toLocaleString('vi-VN')} tài khoản`;
    }

    if (users.length === 0) {
      tbody.innerHTML = '<tr><td colspan="5" class="py-8 text-center text-slate-400">Không tìm thấy tài khoản nào phù hợp.</td></tr>';
      bar.classList.add('hidden');
      return;
    }

    tbody.innerHTML = users.map((u) => `
      <tr class="hover:bg-slate-50">
        <td class="py-3.5 px-5">
          <p class="font-semibold text-slate-900">@${escapeHtml(u.username)}</p>
          <p class="text-xs text-slate-500">${escapeHtml(u.email)}</p>
        </td>
        <td class="py-3.5 px-5">
          <span class="px-2.5 py-0.5 rounded-full text-xs font-bold ${
            u.role === 'Admin' ? 'bg-purple-100 text-purple-700' : 'bg-blue-100 text-blue-700'
          }">${escapeHtml(u.role)}</span>
        </td>
        <td class="py-3.5 px-5 text-center font-semibold text-slate-800">${(u.linkCount || 0).toLocaleString('vi-VN')}</td>
        <td class="py-3.5 px-5 text-center font-semibold text-indigo-600">${(u.totalClicks || 0).toLocaleString('vi-VN')}</td>
        <td class="py-3.5 px-5 text-right text-xs text-slate-500 whitespace-nowrap">${formatDateVN(u.createdAt)}</td>
      </tr>
    `).join('');

    renderAdminUsersPagination(users.length);
  } catch {
    tbody.innerHTML = '<tr><td colspan="5" class="py-8 text-center text-rose-500">Lỗi kết nối tới server.</td></tr>';
    bar.classList.add('hidden');
  }
}

function renderAdminUsersPagination(renderedCount) {
  const bar = document.getElementById('adminUsersPaginationBar');
  const infoEl = document.getElementById('adminUsersPaginationInfo');
  const buttonsEl = document.getElementById('adminUsersPaginationButtons');
  const jumpForm = document.getElementById('adminUsersJumpForm');
  const jumpInput = document.getElementById('adminUsersJumpInput');

  const { page, pageSize, totalItems, totalPages } = adminUsersPagination;
  if (totalItems <= 0) {
    bar.classList.add('hidden');
    return;
  }

  bar.classList.remove('hidden');
  const start = (page - 1) * pageSize + 1;
  const end = Math.min(start + renderedCount - 1, totalItems);
  infoEl.textContent = `Hiển thị ${start.toLocaleString('vi-VN')}–${end.toLocaleString('vi-VN')} trên tổng ${totalItems.toLocaleString('vi-VN')} tài khoản (Trang ${page.toLocaleString('vi-VN')}/${totalPages.toLocaleString('vi-VN')})`;

  if (totalPages <= 1) {
    buttonsEl.innerHTML = '';
    jumpForm.classList.add('hidden');
    return;
  }

  jumpForm.classList.remove('hidden');
  jumpInput.max = String(totalPages);

  const tokens = buildPageTokens(page, totalPages);
  const baseBtn = 'min-w-[30px] h-7 px-2 rounded-lg text-xs font-semibold border transition inline-flex items-center justify-center';
  const parts = [];

  parts.push(`
    <button type="button" data-admin-user-page="${page - 1}" ${page <= 1 ? 'disabled' : ''}
      class="${baseBtn} ${page <= 1 ? 'bg-slate-100 text-slate-300 border-slate-200 cursor-not-allowed' : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-100'}">
      ‹
    </button>
  `);

  for (const token of tokens) {
    if (token === '...') {
      parts.push('<span class="px-1 text-xs text-slate-400 select-none">…</span>');
    } else {
      const isActive = token === page;
      parts.push(`
        <button type="button" data-admin-user-page="${token}"
          class="${baseBtn} ${isActive ? 'bg-purple-600 text-white border-purple-600 shadow-sm' : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-100'}">
          ${token.toLocaleString('vi-VN')}
        </button>
      `);
    }
  }

  parts.push(`
    <button type="button" data-admin-user-page="${page + 1}" ${page >= totalPages ? 'disabled' : ''}
      class="${baseBtn} ${page >= totalPages ? 'bg-slate-100 text-slate-300 border-slate-200 cursor-not-allowed' : 'bg-white text-slate-700 border-slate-200 hover:bg-slate-100'}">
      ›
    </button>
  `);

  buttonsEl.innerHTML = parts.join('');
}

let activeListAbortController = null;

async function loadLinks(silent = false, includeSummary = true) {
  if (appConfig.demoMode) {
    try {
      const saved = localStorage.getItem(STORAGE_KEY_LINKS);
      if (saved) {
        links = JSON.parse(saved);
      } else {
        links = getDefaultSampleLinks();
        saveLinksToLocal();
      }
    } catch {
      links = getDefaultSampleLinks();
    }
    summaryData = null;
    renderAll();
    return;
  }

  if (!authState.user) {
    return;
  }

  if (activeListAbortController) {
    activeListAbortController.abort();
  }
  const controller = new AbortController();
  activeListAbortController = controller;

  const searchSpinner = document.getElementById('adminSearchSpinner');
  const showSearchLoading = document.getElementById('searchInput').value.trim().length > 0;
  if (searchSpinner && showSearchLoading) {
    searchSpinner.classList.remove('hidden');
  }

  try {
    const searchQuery = document.getElementById('searchInput').value.trim();
    const statusFilter = document.getElementById('statusFilter').value;
    const sortBy = document.getElementById('sortSelect').value;

    const params = new URLSearchParams({
      page: String(pagination.page),
      pageSize: String(pagination.pageSize),
      sort: sortBy,
    });
    if (searchQuery) params.set('search', searchQuery);
    if (statusFilter && statusFilter !== 'all') params.set('status', statusFilter);
    if (isAdminUser() && adminOnlyMine) params.set('onlyMine', 'true');

    const summaryParams = isAdminUser() && adminOnlyMine ? '?onlyMine=true' : '';
    const shouldFetchSummary = includeSummary || !summaryData;

    const pagedPromise = authFetch(`${getApiRoot()}/links/paged?${params.toString()}`, {
      headers: { Accept: 'application/json' },
      signal: controller.signal,
    });
    const summaryPromise = shouldFetchSummary
      ? authFetch(`${getApiRoot()}/links/summary${summaryParams}`, {
          headers: { Accept: 'application/json' },
          signal: controller.signal,
        })
      : Promise.resolve(null);

    const [pagedRes, summaryRes] = await Promise.all([pagedPromise, summaryPromise]);

    if (controller.signal.aborted) return;
    if (pagedRes.status === 401) return;
    if (!pagedRes.ok) {
      throw new Error(await extractApiError(pagedRes, `Lỗi HTTP ${pagedRes.status}`));
    }

    const pagedData = await pagedRes.json();
    links = Array.isArray(pagedData.items) ? pagedData.items : [];
    pagination.page = pagedData.page || 1;
    pagination.pageSize = pagedData.pageSize || pagination.pageSize;
    pagination.totalItems = pagedData.totalItems ?? links.length;
    pagination.totalPages = pagedData.totalPages || 1;

    if (summaryRes && summaryRes.ok) {
      summaryData = await summaryRes.json();
    }

    renderAll();
    refreshOpenAnalyticsIfNeeded();
  } catch (err) {
    if (err && err.name === 'AbortError') return;
    if (!silent) {
      showToast(`Không kết nối được tới API (${err.message}). Hãy kiểm tra server ASP.NET Core đang chạy.`, 'error');
    }
  } finally {
    if (searchSpinner && activeListAbortController === controller) {
      searchSpinner.classList.add('hidden');
    }
  }
}

function goToPage(targetPage) {
  const clamped = Math.max(1, Math.min(targetPage, pagination.totalPages || 1));
  if (clamped === pagination.page && !appConfig.demoMode) return;
  pagination.page = clamped;
  if (appConfig.demoMode) {
    renderTable();
  } else {
    // Khi lật trang không cần gọi lại /api/links/summary (KPI không đổi)
    loadLinks(false, false);
  }
}

// ==================== RENDER GIAO DIỆN ====================

function renderAll() {
  renderKPIs();
  renderTable();
}

function renderKPIs() {
  if (!appConfig.demoMode && summaryData) {
    document.getElementById('kpiTotalLinks').textContent = (summaryData.totalLinks || 0).toLocaleString('vi-VN');
    document.getElementById('kpiTotalClicks').textContent = (summaryData.totalClicks || 0).toLocaleString('vi-VN');
    document.getElementById('kpiActiveLinks').textContent = (summaryData.activeLinks || 0).toLocaleString('vi-VN');
    document.getElementById('kpiPausedLinks').textContent = `${(summaryData.pausedLinks || 0).toLocaleString('vi-VN')} link đang tạm ngưng`;

    if (summaryData.topLinkCode) {
      document.getElementById('kpiTopLinkCode').textContent = `/${summaryData.topLinkCode}`;
      document.getElementById('kpiTopLinkClicks').textContent = `${(summaryData.topLinkClicks || 0).toLocaleString('vi-VN')} lượt click`;
    } else {
      document.getElementById('kpiTopLinkCode').textContent = '—';
      document.getElementById('kpiTopLinkClicks').textContent = '0 lượt click';
    }
    return;
  }

  const totalLinks = links.length;
  const totalClicks = links.reduce((sum, item) => sum + (item.clicks || 0), 0);
  const activeCount = links.filter((item) => item.isActive).length;
  const pausedCount = totalLinks - activeCount;

  document.getElementById('kpiTotalLinks').textContent = totalLinks.toLocaleString('vi-VN');
  document.getElementById('kpiTotalClicks').textContent = totalClicks.toLocaleString('vi-VN');
  document.getElementById('kpiActiveLinks').textContent = activeCount.toLocaleString('vi-VN');
  document.getElementById('kpiPausedLinks').textContent = `${pausedCount} link đang tạm ngưng`;

  if (links.length > 0) {
    const topLink = [...links].sort((a, b) => (b.clicks || 0) - (a.clicks || 0))[0];
    document.getElementById('kpiTopLinkCode').textContent = `/${topLink.shortCode}`;
    document.getElementById('kpiTopLinkClicks').textContent = `${(topLink.clicks || 0).toLocaleString('vi-VN')} lượt click`;
  } else {
    document.getElementById('kpiTopLinkCode').textContent = '—';
    document.getElementById('kpiTopLinkClicks').textContent = '0 lượt click';
  }
}

function renderTable() {
  let pageItems = links;

  if (appConfig.demoMode) {
    const searchQuery = document.getElementById('searchInput').value.trim().toLowerCase();
    const statusFilter = document.getElementById('statusFilter').value;
    const sortBy = document.getElementById('sortSelect').value;

    let filtered = links.filter((item) => {
      const matchesSearch =
        !searchQuery ||
        item.shortCode.toLowerCase().includes(searchQuery) ||
        item.originalUrl.toLowerCase().includes(searchQuery) ||
        (item.title && item.title.toLowerCase().includes(searchQuery));

      const matchesStatus =
        statusFilter === 'all' ||
        (statusFilter === 'active' && item.isActive) ||
        (statusFilter === 'paused' && !item.isActive);

      return matchesSearch && matchesStatus;
    });

    if (sortBy === 'most_clicks') {
      filtered.sort((a, b) => (b.clicks || 0) - (a.clicks || 0));
    } else {
      filtered.sort((a, b) => new Date(b.createdAt) - new Date(a.createdAt));
    }

    pagination.totalItems = filtered.length;
    pagination.totalPages = Math.max(1, Math.ceil(filtered.length / pagination.pageSize));
    pagination.page = Math.max(1, Math.min(pagination.page, pagination.totalPages));

    const startIdx = (pagination.page - 1) * pagination.pageSize;
    pageItems = filtered.slice(startIdx, startIdx + pagination.pageSize);
  }

  document.getElementById('tableCountBadge').textContent = `${pagination.totalItems.toLocaleString('vi-VN')} liên kết`;

  const tbody = document.getElementById('linksTableBody');
  const cardList = document.getElementById('linksCardList');
  const emptyState = document.getElementById('emptyState');

  if (pageItems.length === 0) {
    tbody.innerHTML = '';
    if (cardList) cardList.innerHTML = '';
    emptyState.classList.remove('hidden');
    renderPagination();
    return;
  }

  emptyState.classList.add('hidden');
  const host = getDisplayHost();

  tbody.innerHTML = pageItems
    .map((item) => {
      const fullShortUrl = getShortUrl(item);
      const isExpired = item.expiresAt && new Date(item.expiresAt) < new Date();
      const safeId = escapeHtml(item.id);
      return `
        <tr class="hover:bg-slate-50/80 transition group">
          <!-- Link rút gọn -->
          <td class="py-3.5 px-5 align-middle">
            <div class="flex items-center gap-1.5 min-w-0">
              <button
                type="button"
                onclick="visitShortLink('${safeId}')"
                class="font-semibold text-indigo-600 hover:text-indigo-800 hover:underline text-left select-text truncate block min-w-0"
                title="${escapeHtml(fullShortUrl)}"
              >
                ${escapeHtml(host)}/${escapeHtml(item.shortCode)}
              </button>
              <button
                type="button"
                onclick="copyToClipboard('${escapeHtml(fullShortUrl)}')"
                class="p-1.5 rounded-lg text-slate-400 hover:text-indigo-600 hover:bg-indigo-50 transition shrink-0"
                title="Sao chép nhanh"
              >
                <i data-lucide="copy" class="w-3.5 h-3.5"></i>
              </button>
            </div>
            ${
              item.title
                ? `<p class="text-xs text-slate-500 mt-0.5 truncate" title="${escapeHtml(item.title)}">${escapeHtml(item.title)}</p>`
                : ''
            }
            ${
              isAdminUser()
                ? `<span class="inline-flex items-center gap-1 mt-1 px-1.5 py-0.5 rounded bg-purple-50 text-purple-700 border border-purple-100 text-[10px] font-semibold">
                    <i data-lucide="user" class="w-2.5 h-2.5"></i>
                    ${item.ownerUsername ? '@' + escapeHtml(item.ownerUsername) : 'Khách vãng lai'}
                  </span>`
                : ''
            }
          </td>

          <!-- URL gốc -->
          <td class="py-3.5 px-5 align-middle">
            <div class="min-w-0 space-y-1">
              <a
                href="${escapeHtml(item.originalUrl)}"
                target="_blank"
                rel="noopener noreferrer"
                class="text-slate-600 hover:text-indigo-600 truncate block text-sm"
                title="${escapeHtml(item.originalUrl)}"
              >
                ${escapeHtml(item.originalUrl)}
              </a>
              ${
                item.expiresAt
                  ? `<div class="flex items-center">
                      <span class="inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] whitespace-nowrap ${
                        isExpired
                          ? 'bg-rose-50 text-rose-600 border border-rose-200/80 font-medium'
                          : 'bg-slate-100 text-slate-500'
                      }">
                        <i data-lucide="calendar-clock" class="w-3 h-3 shrink-0"></i>
                        ${isExpired ? 'Đã hết hạn:' : 'Hết hạn:'} ${formatDateVN(item.expiresAt)}
                      </span>
                    </div>`
                  : ''
              }
            </div>
          </td>

          <!-- Lượt click -->
          <td class="py-3.5 px-4 align-middle text-center whitespace-nowrap">
            <span class="inline-flex items-center gap-1.5 px-3 py-1 rounded-full text-xs font-bold bg-indigo-50 text-indigo-700 border border-indigo-100">
              <i data-lucide="mouse-pointer-click" class="w-3.5 h-3.5 shrink-0"></i>
              ${(item.clicks || 0).toLocaleString('vi-VN')}
            </span>
          </td>

          <!-- Ngày tạo & Trạng thái -->
          <td class="py-3.5 px-4 align-middle whitespace-nowrap">
            <div class="flex items-center gap-2.5">
              <label class="relative inline-flex items-center cursor-pointer shrink-0" title="Bật/tắt trạng thái hoạt động">
                <input
                  type="checkbox"
                  class="sr-only peer"
                  ${item.isActive ? 'checked' : ''}
                  onchange="toggleLinkStatus('${safeId}')"
                />
                <div class="w-9 h-5 bg-slate-200 rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-white after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-emerald-500"></div>
              </label>
              <div class="min-w-0">
                <p class="text-xs font-semibold ${item.isActive ? 'text-emerald-700' : 'text-slate-500'}">
                  ${item.isActive ? 'Đang hoạt động' : 'Tạm ngưng'}
                </p>
                <p class="text-[11px] text-slate-400">${formatDateVN(item.createdAt)}</p>
              </div>
            </div>
          </td>

          <!-- Thao tác -->
          <td class="py-3.5 px-5 align-middle text-right whitespace-nowrap">
            <div class="inline-flex items-center justify-end gap-1">
              <button
                type="button"
                onclick="openAnalyticsModal('${safeId}')"
                class="p-2 rounded-xl text-slate-500 hover:text-indigo-600 hover:bg-indigo-50 transition"
                title="Xem thống kê &amp; QR Code"
              >
                <i data-lucide="bar-chart-3" class="w-4 h-4"></i>
              </button>
              <button
                type="button"
                onclick="openEditModal('${safeId}')"
                class="p-2 rounded-xl text-slate-500 hover:text-blue-600 hover:bg-blue-50 transition"
                title="Chỉnh sửa"
              >
                <i data-lucide="pencil" class="w-4 h-4"></i>
              </button>
              <button
                type="button"
                onclick="openDeleteModal('${safeId}')"
                class="p-2 rounded-xl text-slate-500 hover:text-rose-600 hover:bg-rose-50 transition"
                title="Xóa liên kết"
              >
                <i data-lucide="trash-2" class="w-4 h-4"></i>
              </button>
            </div>
          </td>
        </tr>
      `;
    })
    .join('');

  lucide.createIcons({ nodes: [tbody] });

  if (cardList) {
    cardList.innerHTML = pageItems
      .map((item) => {
        const fullShortUrl = getShortUrl(item);
        const isExpired = item.expiresAt && new Date(item.expiresAt) < new Date();
        const safeId = escapeHtml(item.id);
        return `
          <div class="p-4 space-y-3 hover:bg-slate-50/70 transition">
            <div class="flex items-start justify-between gap-2">
              <div class="min-w-0 flex-1">
                <div class="flex items-center gap-1.5 min-w-0">
                  <button
                    type="button"
                    onclick="visitShortLink('${safeId}')"
                    class="font-semibold text-indigo-600 hover:text-indigo-800 hover:underline text-left select-text truncate block min-w-0 text-sm"
                    title="${escapeHtml(fullShortUrl)}"
                  >
                    ${escapeHtml(host)}/${escapeHtml(item.shortCode)}
                  </button>
                  <button
                    type="button"
                    onclick="copyToClipboard('${escapeHtml(fullShortUrl)}')"
                    class="p-1.5 rounded-lg text-slate-400 hover:text-indigo-600 hover:bg-indigo-50 transition shrink-0"
                    title="Sao chép nhanh"
                  >
                    <i data-lucide="copy" class="w-3.5 h-3.5"></i>
                  </button>
                </div>
                ${
                  item.title
                    ? `<p class="text-xs text-slate-500 mt-0.5 truncate" title="${escapeHtml(item.title)}">${escapeHtml(item.title)}</p>`
                    : ''
                }
                ${
                  isAdminUser()
                    ? `<span class="inline-flex items-center gap-1 mt-1 px-1.5 py-0.5 rounded bg-purple-50 text-purple-700 border border-purple-100 text-[10px] font-semibold">
                        <i data-lucide="user" class="w-2.5 h-2.5"></i>
                        ${item.ownerUsername ? '@' + escapeHtml(item.ownerUsername) : 'Khách vãng lai'}
                      </span>`
                    : ''
                }
              </div>
              <span class="inline-flex items-center gap-1 px-2.5 py-1 rounded-full text-xs font-bold bg-indigo-50 text-indigo-700 border border-indigo-100 shrink-0">
                <i data-lucide="mouse-pointer-click" class="w-3.5 h-3.5 shrink-0"></i>
                ${(item.clicks || 0).toLocaleString('vi-VN')}
              </span>
            </div>

            <div class="min-w-0 space-y-1">
              <a
                href="${escapeHtml(item.originalUrl)}"
                target="_blank"
                rel="noopener noreferrer"
                class="text-slate-600 hover:text-indigo-600 truncate block text-xs"
                title="${escapeHtml(item.originalUrl)}"
              >
                ${escapeHtml(item.originalUrl)}
              </a>
              ${
                item.expiresAt
                  ? `<span class="inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] whitespace-nowrap ${
                      isExpired
                        ? 'bg-rose-50 text-rose-600 border border-rose-200/80 font-medium'
                        : 'bg-slate-100 text-slate-500'
                    }">
                      <i data-lucide="calendar-clock" class="w-3 h-3 shrink-0"></i>
                      ${isExpired ? 'Đã hết hạn:' : 'Hết hạn:'} ${formatDateVN(item.expiresAt)}
                    </span>`
                  : ''
              }
            </div>

            <div class="flex flex-wrap items-center justify-between gap-2 pt-2 border-t border-slate-100">
              <div class="flex items-center gap-2">
                <label class="relative inline-flex items-center cursor-pointer shrink-0">
                  <input
                    type="checkbox"
                    class="sr-only peer"
                    ${item.isActive ? 'checked' : ''}
                    onchange="toggleLinkStatus('${safeId}')"
                  />
                  <div class="w-9 h-5 bg-slate-200 rounded-full peer peer-checked:after:translate-x-full peer-checked:after:border-white after:content-[''] after:absolute after:top-[2px] after:left-[2px] after:bg-white after:border-slate-300 after:border after:rounded-full after:h-4 after:w-4 after:transition-all peer-checked:bg-emerald-500"></div>
                </label>
                <span class="text-xs font-semibold ${item.isActive ? 'text-emerald-700' : 'text-slate-500'}">
                  ${item.isActive ? 'Đang hoạt động' : 'Tạm ngưng'}
                </span>
                <span class="text-[11px] text-slate-400">&bull; ${formatDateVN(item.createdAt)}</span>
              </div>
              <div class="inline-flex items-center gap-1">
                <button
                  type="button"
                  onclick="openAnalyticsModal('${safeId}')"
                  class="p-2 rounded-xl text-slate-500 hover:text-indigo-600 hover:bg-indigo-50 transition"
                  title="Xem thống kê &amp; QR Code"
                >
                  <i data-lucide="bar-chart-3" class="w-4 h-4"></i>
                </button>
                <button
                  type="button"
                  onclick="openEditModal('${safeId}')"
                  class="p-2 rounded-xl text-slate-500 hover:text-blue-600 hover:bg-blue-50 transition"
                  title="Chỉnh sửa"
                >
                  <i data-lucide="pencil" class="w-4 h-4"></i>
                </button>
                <button
                  type="button"
                  onclick="openDeleteModal('${safeId}')"
                  class="p-2 rounded-xl text-slate-500 hover:text-rose-600 hover:bg-rose-50 transition"
                  title="Xóa liên kết"
                >
                  <i data-lucide="trash-2" class="w-4 h-4"></i>
                </button>
              </div>
            </div>
          </div>
        `;
      })
      .join('');
    lucide.createIcons({ nodes: [cardList] });
  }

  renderPagination();
}

function buildPageList(currentPage, totalPages) {
  if (totalPages <= 7) {
    return Array.from({ length: totalPages }, (_, i) => i + 1);
  }

  const pages = [1];
  const start = Math.max(2, currentPage - 1);
  const end = Math.min(totalPages - 1, currentPage + 1);

  if (start > 2) pages.push('...');
  for (let p = start; p <= end; p++) pages.push(p);
  if (end < totalPages - 1) pages.push('...');
  pages.push(totalPages);
  return pages;
}

function renderPagination() {
  const bar = document.getElementById('paginationBar');
  if (pagination.totalItems === 0) {
    bar.classList.add('hidden');
    return;
  }

  bar.classList.remove('hidden');

  const startItem = (pagination.page - 1) * pagination.pageSize + 1;
  const endItem = Math.min(pagination.page * pagination.pageSize, pagination.totalItems);
  document.getElementById('paginationInfo').textContent =
    `Hiển thị ${startItem.toLocaleString('vi-VN')}–${endItem.toLocaleString('vi-VN')} trên tổng ${pagination.totalItems.toLocaleString('vi-VN')} liên kết (Trang ${pagination.page.toLocaleString('vi-VN')} / ${pagination.totalPages.toLocaleString('vi-VN')})`;

  const jumpInput = document.getElementById('jumpPageInput');
  jumpInput.max = String(pagination.totalPages);

  const container = document.getElementById('paginationButtons');
  const pages = buildPageList(pagination.page, pagination.totalPages);

  const navBtn = (label, target, disabled, title) => `
    <button
      type="button"
      onclick="goToPage(${target})"
      ${disabled ? 'disabled' : ''}
      title="${title}"
      class="px-2.5 py-1.5 rounded-lg text-xs font-semibold border transition ${
        disabled
          ? 'bg-slate-100 text-slate-300 border-slate-200 cursor-not-allowed'
          : 'bg-white text-slate-700 border-slate-200 hover:bg-indigo-50 hover:text-indigo-700 hover:border-indigo-200'
      }"
    >${label}</button>
  `;

  let html = '';
  html += navBtn('&laquo;', 1, pagination.page <= 1, 'Trang đầu');
  html += navBtn('&lsaquo;', pagination.page - 1, pagination.page <= 1, 'Trang trước');

  for (const p of pages) {
    if (p === '...') {
      html += `<span class="px-2 py-1 text-xs text-slate-400 select-none">&hellip;</span>`;
    } else {
      const isCurrent = p === pagination.page;
      html += `
        <button
          type="button"
          onclick="goToPage(${p})"
          class="min-w-[32px] px-2.5 py-1.5 rounded-lg text-xs font-semibold border transition ${
            isCurrent
              ? 'bg-indigo-600 text-white border-indigo-600 shadow-sm'
              : 'bg-white text-slate-700 border-slate-200 hover:bg-indigo-50 hover:text-indigo-700 hover:border-indigo-200'
          }"
        >${p.toLocaleString('vi-VN')}</button>
      `;
    }
  }

  html += navBtn('&rsaquo;', pagination.page + 1, pagination.page >= pagination.totalPages, 'Trang sau');
  html += navBtn('&raquo;', pagination.totalPages, pagination.page >= pagination.totalPages, 'Trang cuối');

  container.innerHTML = html;
}

// ==================== CÁC HÀNH ĐỘNG CRUD & CHUYỂN HƯỚNG THẬT ====================

// 1. Tạo link mới (POST /api/links)
document.getElementById('createLinkForm').addEventListener('submit', async (e) => {
  e.preventDefault();

  const originalUrlInput = document.getElementById('originalUrlInput');
  const customAliasInput = document.getElementById('customAliasInput');
  const titleInput = document.getElementById('titleInput');
  const expiresAtInput = document.getElementById('expiresAtInput');
  const urlErrorMsg = document.getElementById('urlErrorMsg');
  const aliasErrorMsg = document.getElementById('aliasErrorMsg');
  const submitBtn = document.getElementById('createSubmitBtn');

  const originalUrl = originalUrlInput.value.trim();
  let shortCode = customAliasInput.value.trim();
  const title = titleInput.value.trim();
  const expiresAt = expiresAtInput.value;

  urlErrorMsg.classList.add('hidden');
  aliasErrorMsg.classList.add('hidden');
  document.getElementById('aliasSuggestionBox').classList.add('hidden');
  originalUrlInput.classList.remove('border-rose-400');

  if (!isValidHttpUrl(originalUrl)) {
    urlErrorMsg.classList.remove('hidden');
    originalUrlInput.classList.add('border-rose-400');
    originalUrlInput.focus();
    return;
  }

  if (shortCode && !/^[a-zA-Z0-9_-]{3,40}$/.test(shortCode)) {
    aliasErrorMsg.textContent = 'Mã chỉ gồm chữ, số, dấu gạch ngang (-) hoặc gạch dưới (_), từ 3-40 ký tự.';
    aliasErrorMsg.classList.remove('hidden');
    return;
  }

  if (appConfig.demoMode) {
    if (shortCode) {
      if (links.some((l) => l.shortCode.toLowerCase() === shortCode.toLowerCase())) {
        aliasErrorMsg.textContent = 'Mã rút gọn này đã tồn tại. Vui lòng chọn mã khác.';
        aliasErrorMsg.classList.remove('hidden');
        return;
      }
    } else {
      do {
        shortCode = generateRandomCode(6);
      } while (links.some((l) => l.shortCode.toLowerCase() === shortCode.toLowerCase()));
    }

    const newLink = {
      id: 'demo-' + Date.now(),
      shortCode,
      originalUrl,
      title: title || null,
      clicks: 0,
      isActive: true,
      createdAt: new Date().toISOString(),
      expiresAt: expiresAt || null,
      dailyClicks: [0, 0, 0, 0, 0, 0, 0],
    };

    links.unshift(newLink);
    saveLinksToLocal();
    renderAll();
    showCreatedResult(newLink);
    resetCreateForm();
    showToast('Đã tạo link rút gọn (Demo)!', 'success');
    return;
  }

  // Chế độ Backend API thật
  submitBtn.disabled = true;
  try {
    const payload = {
      originalUrl,
      shortCode: shortCode || null,
      title: title || null,
      expiresAt: expiresAt || null,
    };

    const res = await authFetch(`${getApiRoot()}/links`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    });

    if (!res.ok) {
      const errPayload = await extractApiErrorPayload(res, 'Không thể tạo link rút gọn.');
      if (res.status === 409) {
        aliasErrorMsg.textContent = errPayload.message;
        aliasErrorMsg.classList.remove('hidden');
        if (errPayload.suggestedShortCode) {
          const suggestionBox = document.getElementById('aliasSuggestionBox');
          const applyBtn = document.getElementById('applySuggestedAliasBtn');
          applyBtn.textContent = `Dùng: ${errPayload.suggestedShortCode}`;
          applyBtn.dataset.code = errPayload.suggestedShortCode;
          suggestionBox.classList.remove('hidden');
        }
      }
      showToast(errPayload.message, 'error');
      return;
    }

    const created = await res.json();
    pagination.page = 1;
    await loadLinks(true);
    showCreatedResult(created);
    resetCreateForm();
    if (isAdminUser() && !adminOnlyMine) {
      showToast('Đã tạo link thành công! Link của Admin được lưu ở mục "Chỉ của tôi".', 'success');
    } else {
      showToast('Đã tạo và lưu link rút gọn vào SQL Server!', 'success');
    }
  } catch (err) {
    showToast(`Lỗi kết nối API: ${err.message}`, 'error');
  } finally {
    submitBtn.disabled = false;
  }
});

function showCreatedResult(link) {
  lastCreatedLinkId = link.id;
  const fullUrl = getShortUrl(link);
  const anchor = document.getElementById('resultShortUrl');
  anchor.textContent = fullUrl;
  anchor.href = fullUrl;
  document.getElementById('resultOriginalUrl').textContent = link.originalUrl;
  document.getElementById('createResultBox').classList.remove('hidden');
}

function resetCreateForm() {
  document.getElementById('originalUrlInput').value = '';
  document.getElementById('customAliasInput').value = '';
  document.getElementById('titleInput').value = '';
  document.getElementById('expiresAtInput').value = '';
  resetAliasLiveState();
}

// Kiểm tra định dạng mã rút gọn tức thì (0ms)
function validateAliasLocally(rawCode) {
  const code = rawCode.trim();
  if (code.length < 3) {
    return { valid: false, message: `Chưa đủ 3 ký tự (hiện tại ${code.length}/3–40 ký tự).` };
  }
  if (code.length > 40) {
    return { valid: false, message: `Vượt quá giới hạn 40 ký tự (hiện tại ${code.length}/40 ký tự).` };
  }
  if (!/^[a-zA-Z0-9_-]+$/.test(code)) {
    return { valid: false, message: "Chỉ được dùng chữ không dấu (a-z, A-Z), số (0-9), '-' hoặc '_'." };
  }
  if (RESERVED_CODES.has(code.toLowerCase())) {
    return { valid: false, message: `Mã '${code}' trùng đường dẫn hệ thống. Vui lòng chọn mã khác.` };
  }
  return { valid: true, message: '' };
}

function setAliasBorderState(wrapper, state) {
  wrapper.classList.remove('border-slate-300', 'border-rose-400', 'border-emerald-500');
  if (state === 'error') wrapper.classList.add('border-rose-400');
  else if (state === 'ok') wrapper.classList.add('border-emerald-500');
  else wrapper.classList.add('border-slate-300');
}

function resetAliasLiveState() {
  clearTimeout(aliasCheckTimer);
  aliasCheckSeq++;
  const countEl = document.getElementById('aliasCharCount');
  const statusEl = document.getElementById('aliasStatusMsg');
  const errorEl = document.getElementById('aliasErrorMsg');
  const suggestionBox = document.getElementById('aliasSuggestionBox');
  const wrapper = document.getElementById('customAliasWrapper');

  countEl.textContent = '0/40';
  countEl.className = 'text-[11px] font-medium text-slate-400';
  statusEl.classList.add('hidden');
  errorEl.classList.add('hidden');
  suggestionBox.classList.add('hidden');
  setAliasBorderState(wrapper, 'default');
}

function handleCreateAliasLiveInput() {
  const input = document.getElementById('customAliasInput');
  const countEl = document.getElementById('aliasCharCount');
  const statusEl = document.getElementById('aliasStatusMsg');
  const errorEl = document.getElementById('aliasErrorMsg');
  const suggestionBox = document.getElementById('aliasSuggestionBox');
  const applyBtn = document.getElementById('applySuggestedAliasBtn');
  const wrapper = document.getElementById('customAliasWrapper');

  const raw = input.value;
  const code = raw.trim();
  const len = code.length;

  errorEl.classList.add('hidden');
  suggestionBox.classList.add('hidden');
  clearTimeout(aliasCheckTimer);

  countEl.textContent = `${len}/40`;
  if (len === 0) {
    resetAliasLiveState();
    return;
  }

  if (len < 3 || len > 40) {
    countEl.className = 'text-[11px] font-semibold text-rose-600';
  } else {
    countEl.className = 'text-[11px] font-semibold text-emerald-600';
  }

  const localCheck = validateAliasLocally(raw);
  if (!localCheck.valid) {
    statusEl.textContent = `✗ ${localCheck.message}`;
    statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
    setAliasBorderState(wrapper, 'error');
    return;
  }

  // Chế độ Demo: kiểm tra ngay trên mảng cục bộ
  if (appConfig.demoMode) {
    const exists = links.some((l) => l.shortCode.toLowerCase() === code.toLowerCase());
    if (exists) {
      statusEl.textContent = `✗ Mã '${code}' đã tồn tại.`;
      statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
      setAliasBorderState(wrapper, 'error');
    } else {
      statusEl.textContent = `✓ Mã '${code}' chưa tồn tại — có thể sử dụng!`;
      statusEl.className = 'mt-1 text-xs font-medium text-emerald-600';
      setAliasBorderState(wrapper, 'ok');
    }
    return;
  }

  // Chế độ API thật: debounce 300ms gọi GET /api/links/check-code
  const seq = ++aliasCheckSeq;
  statusEl.textContent = 'Đang kiểm tra mã rút gọn...';
  statusEl.className = 'mt-1 text-xs font-medium text-slate-500';
  setAliasBorderState(wrapper, 'default');

  aliasCheckTimer = setTimeout(async () => {
    try {
      const res = await authFetch(`${getApiRoot()}/links/check-code?code=${encodeURIComponent(code)}`, {
        headers: { Accept: 'application/json' },
      });
      if (seq !== aliasCheckSeq) return;
      if (!res.ok) return;

      const data = await res.json();
      if (seq !== aliasCheckSeq) return;

      if (data.isValid && data.isAvailable) {
        statusEl.textContent = `✓ ${data.message}`;
        statusEl.className = 'mt-1 text-xs font-medium text-emerald-600';
        setAliasBorderState(wrapper, 'ok');
        suggestionBox.classList.add('hidden');
      } else {
        statusEl.textContent = `✗ ${data.message}`;
        statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
        setAliasBorderState(wrapper, 'error');
        if (data.suggestedShortCode) {
          applyBtn.textContent = `Dùng: ${data.suggestedShortCode}`;
          applyBtn.dataset.code = data.suggestedShortCode;
          suggestionBox.classList.remove('hidden');
        }
      }
    } catch {
      if (seq === aliasCheckSeq) {
        statusEl.classList.add('hidden');
      }
    }
  }, 300);
}

function handleEditAliasLiveInput() {
  const id = document.getElementById('editLinkId').value;
  const input = document.getElementById('editShortCode');
  const countEl = document.getElementById('editAliasCharCount');
  const statusEl = document.getElementById('editAliasStatusMsg');

  const raw = input.value;
  const code = raw.trim();
  const len = code.length;

  clearTimeout(editAliasCheckTimer);
  countEl.textContent = `${len}/40`;

  if (len === 0) {
    countEl.className = 'text-[11px] font-semibold text-rose-600';
    statusEl.textContent = '✗ Mã rút gọn không được để trống.';
    statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
    return;
  }

  countEl.className = (len < 3 || len > 40)
    ? 'text-[11px] font-semibold text-rose-600'
    : 'text-[11px] font-semibold text-emerald-600';

  const localCheck = validateAliasLocally(raw);
  if (!localCheck.valid) {
    statusEl.textContent = `✗ ${localCheck.message}`;
    statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
    return;
  }

  if (appConfig.demoMode) {
    const exists = links.some((l) => String(l.id) !== String(id) && l.shortCode.toLowerCase() === code.toLowerCase());
    statusEl.textContent = exists
      ? `✗ Mã '${code}' đã được dùng bởi link khác.`
      : `✓ Mã '${code}' có thể sử dụng!`;
    statusEl.className = exists
      ? 'mt-1 text-xs font-medium text-rose-600'
      : 'mt-1 text-xs font-medium text-emerald-600';
    return;
  }

  const seq = ++editAliasCheckSeq;
  statusEl.textContent = 'Đang kiểm tra mã rút gọn...';
  statusEl.className = 'mt-1 text-xs font-medium text-slate-500';

  editAliasCheckTimer = setTimeout(async () => {
    try {
      const res = await authFetch(`${getApiRoot()}/links/check-code?code=${encodeURIComponent(code)}&excludeId=${encodeURIComponent(id)}`, {
        headers: { Accept: 'application/json' },
      });
      if (seq !== editAliasCheckSeq || !res.ok) return;
      const data = await res.json();
      if (seq !== editAliasCheckSeq) return;

      if (data.isValid && data.isAvailable) {
        statusEl.textContent = `✓ ${data.message}`;
        statusEl.className = 'mt-1 text-xs font-medium text-emerald-600';
      } else {
        const extra = data.suggestedShortCode ? ` (Gợi ý: ${data.suggestedShortCode})` : '';
        statusEl.textContent = `✗ ${data.message}${extra}`;
        statusEl.className = 'mt-1 text-xs font-medium text-rose-600';
      }
    } catch {
      if (seq === editAliasCheckSeq) statusEl.classList.add('hidden');
    }
  }, 300);
}

// 2. Truy cập link rút gọn (Chuyển hướng HTTP 302 thật khi dùng Backend API)
function visitShortLink(id) {
  // Nếu người dùng đang bôi đen dòng link để bấm Ctrl+C thì không mở tab / không cộng click
  const selectedText = window.getSelection ? window.getSelection().toString().trim() : '';
  if (selectedText.length > 0) return;

  const link = findLinkById(id);
  if (!link) return;

  if (!link.isActive) {
    showToast('Liên kết này đang tạm ngưng hoạt động!', 'error');
    return;
  }

  if (link.expiresAt && new Date(link.expiresAt) < new Date()) {
    showToast('Liên kết này đã hết hạn sử dụng!', 'error');
    return;
  }

  if (appConfig.demoMode) {
    link.clicks = (link.clicks || 0) + 1;
    if (!Array.isArray(link.dailyClicks) || link.dailyClicks.length !== 7) {
      link.dailyClicks = [0, 0, 0, 0, 0, 0, 1];
    } else {
      link.dailyClicks[6] += 1;
    }
    saveLinksToLocal();
    renderAll();
    refreshOpenAnalyticsIfNeeded();
    showToast(`Đã ghi nhận +1 lượt click (Demo) cho /${link.shortCode}`, 'info');
    return;
  }

  // Mở tab mới tới /{shortCode} để server ASP.NET Core redirect HTTP 302 & lưu ClickLog
  window.open(getShortUrl(link), '_blank', 'noopener,noreferrer');

  // Cập nhật nhanh giao diện (+1 lượt click & Link nổi bật nhất nếu vượt mốc) rồi đồng bộ chính xác với SQL Server
  link.clicks = (link.clicks || 0) + 1;
  if (summaryData) {
    summaryData.totalClicks = (summaryData.totalClicks || 0) + 1;
    if (
      summaryData.topLinkCode &&
      summaryData.topLinkCode.toLowerCase() === link.shortCode.toLowerCase()
    ) {
      summaryData.topLinkClicks = Math.max((summaryData.topLinkClicks || 0) + 1, link.clicks);
    } else if (link.clicks > (summaryData.topLinkClicks || 0)) {
      summaryData.topLinkCode = link.shortCode;
      summaryData.topLinkClicks = link.clicks;
    }
  }
  renderAll();
  showToast(`Đang chuyển hướng /${link.shortCode}...`, 'info');

  // Đồng bộ lại số liệu thật từ SQL Server ngay sau khi redirect hoàn tất
  setTimeout(() => loadLinks(true, true), 500);
}

// 3. Bật / tắt trạng thái (PATCH /api/links/{id}/toggle) - dùng Optimistic UI tức thì, không gọi thừa loadLinks() quét lại 1M dòng
const togglingLinkIds = new Set();

async function toggleLinkStatus(id) {
  const link = findLinkById(id);
  if (!link) return;

  if (appConfig.demoMode) {
    link.isActive = !link.isActive;
    saveLinksToLocal();
    renderAll();
    showToast(link.isActive ? `Đã kích hoạt lại /${link.shortCode}` : `Đã tạm ngưng /${link.shortCode}`, 'info');
    return;
  }

  if (togglingLinkIds.has(link.id)) return;
  togglingLinkIds.add(link.id);

  // Cập nhật ngay trên giao diện (Optimistic UI - phản hồi 0 ms)
  const previousActive = link.isActive;
  const nextActive = !previousActive;
  const delta = nextActive ? 1 : -1;

  link.isActive = nextActive;
  if (summaryData) {
    summaryData.activeLinks = Math.max(0, (summaryData.activeLinks || 0) + delta);
    summaryData.pausedLinks = Math.max(0, (summaryData.pausedLinks || 0) - delta);
  }
  renderAll();

  try {
    const res = await authFetch(`${getApiRoot()}/links/${link.id}/toggle`, {
      method: 'PATCH',
    });
    if (!res.ok) {
      // Hoàn tác nếu server từ chối
      link.isActive = previousActive;
      if (summaryData) {
        summaryData.activeLinks = Math.max(0, (summaryData.activeLinks || 0) - delta);
        summaryData.pausedLinks = Math.max(0, (summaryData.pausedLinks || 0) + delta);
      }
      const msg = await extractApiError(res, 'Không thể đổi trạng thái liên kết.');
      showToast(msg, 'error');
      renderAll();
      return;
    }

    const updated = await res.json();
    const idx = links.findIndex((x) => x.id === updated.id);
    const statusFilter = document.getElementById('statusFilter')?.value || 'all';
    const matchesCurrentFilter =
      statusFilter === 'all' ||
      (statusFilter === 'active' && updated.isActive) ||
      (statusFilter === 'paused' && !updated.isActive);

    if (idx !== -1) {
      if (matchesCurrentFilter) {
        links[idx] = updated;
      } else {
        links.splice(idx, 1);
        pagination.totalItems = Math.max(0, (pagination.totalItems || 1) - 1);
      }
    }

    renderAll();
    showToast(updated.isActive ? `Đã kích hoạt lại /${updated.shortCode}` : `Đã tạm ngưng /${updated.shortCode}`, 'info');
  } catch (err) {
    // Hoàn tác khi mất kết nối
    link.isActive = previousActive;
    if (summaryData) {
      summaryData.activeLinks = Math.max(0, (summaryData.activeLinks || 0) - delta);
      summaryData.pausedLinks = Math.max(0, (summaryData.pausedLinks || 0) + delta);
    }
    showToast(`Lỗi kết nối API: ${err.message}`, 'error');
    renderAll();
  } finally {
    togglingLinkIds.delete(link.id);
  }
}

// ==================== MODALS ====================

function openModal(modalId) {
  document.getElementById(modalId).classList.remove('hidden');
}

function closeModal(modalId) {
  document.getElementById(modalId).classList.add('hidden');
}

document.querySelectorAll('[data-close-modal]').forEach((btn) => {
  btn.addEventListener('click', () => closeModal(btn.getAttribute('data-close-modal')));
});

['apiConfigModal', 'analyticsModal', 'editModal', 'deleteModal', 'authModal', 'adminUsersModal'].forEach((id) => {
  document.getElementById(id).addEventListener('click', (e) => {
    if (e.target.id === id) closeModal(id);
  });
});

// Modal Cấu hình API (nếu có nút mở)
const openApiConfigBtnEl = document.getElementById('openApiConfigBtn');
if (openApiConfigBtnEl) {
  openApiConfigBtnEl.addEventListener('click', () => {
    document.getElementById('apiBaseUrlInput').value = appConfig.baseUrl;
    document.getElementById('demoModeToggle').checked = appConfig.demoMode;
    openModal('apiConfigModal');
  });
}

document.getElementById('apiConfigForm').addEventListener('submit', (e) => {
  e.preventDefault();
  appConfig.baseUrl = document.getElementById('apiBaseUrlInput').value.trim() || getDefaultApiBaseUrl();
  appConfig.demoMode = document.getElementById('demoModeToggle').checked;
  saveConfig();
  updateAuthUI();
  closeModal('apiConfigModal');
  showToast('Đã lưu cấu hình kết nối!', 'success');
  loadLinks();
});

document.getElementById('resetDemoDataBtn').addEventListener('click', () => {
  if (!appConfig.demoMode) {
    showToast('Nút này chỉ áp dụng khi đang bật Chế độ Demo (LocalStorage).', 'info');
    return;
  }
  links = getDefaultSampleLinks();
  saveLinksToLocal();
  renderAll();
  closeModal('apiConfigModal');
  showToast('Đã khôi phục dữ liệu mẫu Demo!', 'info');
});

// Modal Chi tiết & Thống kê Click
function openAnalyticsModal(id) {
  const link = findLinkById(id);
  if (!link) return;

  currentAnalyticsLinkId = link.id;
  const fullShortUrl = getShortUrl(link);

  document.getElementById('analyticsSubtitle').textContent = link.title || 'Không có ghi chú';
  const shortAnchor = document.getElementById('analyticsShortUrl');
  shortAnchor.textContent = fullShortUrl;
  shortAnchor.href = fullShortUrl;
  shortAnchor.onclick = (e) => {
    e.preventDefault();
    visitShortLink(link.id);
  };

  document.getElementById('analyticsOriginalUrl').textContent = link.originalUrl;
  document.getElementById('analyticsTotalClicks').textContent = (link.clicks || 0).toLocaleString('vi-VN');
  document.getElementById('analyticsCreatedAt').textContent = formatDateVN(link.createdAt);

  const statusBadge = document.getElementById('analyticsStatusBadge');
  if (link.isActive) {
    statusBadge.textContent = 'Đang hoạt động';
    statusBadge.className = 'px-2.5 py-0.5 rounded-full text-xs font-semibold bg-emerald-100 text-emerald-700';
  } else {
    statusBadge.textContent = 'Tạm ngưng';
    statusBadge.className = 'px-2.5 py-0.5 rounded-full text-xs font-semibold bg-slate-200 text-slate-600';
  }

  document.getElementById('analyticsCopyBtn').onclick = () => copyToClipboard(fullShortUrl);
  document.getElementById('testVisitBtn').onclick = () => visitShortLink(link.id);

  // Tạo mã QR Code
  const qrContainer = document.getElementById('qrCodeContainer');
  qrContainer.innerHTML = '';
  new QRCode(qrContainer, {
    text: fullShortUrl,
    width: 132,
    height: 132,
    colorDark: '#1e1b4b',
    colorLight: '#ffffff',
    correctLevel: QRCode.CorrectLevel.H,
  });

  // Vẽ biểu đồ 7 ngày gần nhất
  const ctx = document.getElementById('clicksChartCanvas').getContext('2d');
  if (clicksChartInstance) {
    clicksChartInstance.destroy();
  }

  const dataPoints = Array.isArray(link.dailyClicks) && link.dailyClicks.length === 7
    ? [...link.dailyClicks]
    : [0, 0, 0, 0, 0, 0, 0];

  clicksChartInstance = new Chart(ctx, {
    type: 'bar',
    data: {
      labels: getLast7DaysLabels(),
      datasets: [
        {
          label: 'Lượt click',
          data: dataPoints,
          backgroundColor: 'rgba(79, 70, 229, 0.85)',
          hoverBackgroundColor: 'rgba(67, 56, 202, 1)',
          borderRadius: 6,
          maxBarThickness: 36,
        },
      ],
    },
    options: {
      responsive: true,
      maintainAspectRatio: false,
      plugins: {
        legend: { display: false },
        tooltip: {
          backgroundColor: '#0f172a',
          padding: 10,
          cornerRadius: 8,
          callbacks: {
            label: (context) => ` ${context.parsed.y} lượt click`,
          },
        },
      },
      scales: {
        y: {
          beginAtZero: true,
          ticks: { precision: 0, color: '#64748b', font: { size: 11 } },
          grid: { color: '#e2e8f0', drawBorder: false },
        },
        x: {
          ticks: { color: '#64748b', font: { size: 11 } },
          grid: { display: false },
        },
      },
    },
  });

  openModal('analyticsModal');
}

function refreshOpenAnalyticsIfNeeded() {
  if (currentAnalyticsLinkId === null) return;
  if (document.getElementById('analyticsModal').classList.contains('hidden')) return;

  const link = findLinkById(currentAnalyticsLinkId);
  if (!link) return;

  document.getElementById('analyticsTotalClicks').textContent = (link.clicks || 0).toLocaleString('vi-VN');
  if (clicksChartInstance && Array.isArray(link.dailyClicks) && link.dailyClicks.length === 7) {
    clicksChartInstance.data.datasets[0].data = [...link.dailyClicks];
    clicksChartInstance.update();
  }
}

// Tải mã QR dạng PNG
document.getElementById('downloadQrBtn').addEventListener('click', () => {
  const qrCanvas = document.querySelector('#qrCodeContainer canvas');
  const qrImg = document.querySelector('#qrCodeContainer img');
  let dataUrl = '';
  if (qrCanvas) {
    dataUrl = qrCanvas.toDataURL('image/png');
  } else if (qrImg) {
    dataUrl = qrImg.src;
  }
  if (dataUrl) {
    const a = document.createElement('a');
    a.href = dataUrl;
    a.download = `qrcode-${currentAnalyticsLinkId || 'shortlink'}.png`;
    a.click();
    showToast('Đang tải xuống mã QR Code!', 'success');
  }
});

// 4. Chỉnh sửa link (PUT /api/links/{id})
function openEditModal(id) {
  const link = findLinkById(id);
  if (!link) return;

  document.getElementById('editLinkId').value = link.id;
  document.getElementById('editOriginalUrl').value = link.originalUrl;
  document.getElementById('editShortCode').value = link.shortCode;
  document.getElementById('editTitle').value = link.title || '';
  document.getElementById('editExpiresAt').value = toDateInputValue(link.expiresAt);
  document.getElementById('editAliasCharCount').textContent = `${link.shortCode.length}/40`;
  document.getElementById('editAliasCharCount').className = 'text-[11px] font-semibold text-emerald-600';
  document.getElementById('editAliasStatusMsg').classList.add('hidden');

  openModal('editModal');
}

document.getElementById('editLinkForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const id = document.getElementById('editLinkId').value;
  const originalUrl = document.getElementById('editOriginalUrl').value.trim();
  const shortCode = document.getElementById('editShortCode').value.trim();
  const title = document.getElementById('editTitle').value.trim();
  const expiresAt = document.getElementById('editExpiresAt').value;

  if (!isValidHttpUrl(originalUrl)) {
    showToast('URL gốc không hợp lệ (cần bắt đầu bằng http:// hoặc https://).', 'error');
    return;
  }
  if (!/^[a-zA-Z0-9_-]{3,40}$/.test(shortCode)) {
    showToast('Mã rút gọn không hợp lệ (3-40 ký tự, không dấu/khoảng trắng).', 'error');
    return;
  }

  if (appConfig.demoMode) {
    if (links.some((l) => String(l.id) !== String(id) && l.shortCode.toLowerCase() === shortCode.toLowerCase())) {
      showToast('Mã rút gọn này đã được sử dụng bởi link khác.', 'error');
      return;
    }
    const idx = links.findIndex((l) => String(l.id) === String(id));
    if (idx !== -1) {
      links[idx] = { ...links[idx], originalUrl, shortCode, title: title || null, expiresAt: expiresAt || null };
      saveLinksToLocal();
      renderAll();
      closeModal('editModal');
      showToast('Đã cập nhật liên kết (Demo)!', 'success');
    }
    return;
  }

  const submitBtn = document.getElementById('editSubmitBtn');
  submitBtn.disabled = true;
  try {
    const res = await authFetch(`${getApiRoot()}/links/${id}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        originalUrl,
        shortCode,
        title: title || null,
        expiresAt: expiresAt || null,
      }),
    });

    if (!res.ok) {
      const msg = await extractApiError(res, 'Không thể cập nhật liên kết.');
      showToast(msg, 'error');
      return;
    }

    const updated = await res.json();
    const idx = links.findIndex((l) => String(l.id) === String(id));
    if (idx !== -1) links[idx] = updated;
    renderAll();
    closeModal('editModal');
    showToast('Đã cập nhật liên kết vào SQL Server!', 'success');
  } catch (err) {
    showToast(`Lỗi kết nối API: ${err.message}`, 'error');
  } finally {
    submitBtn.disabled = false;
  }
});

// 5. Xóa link (DELETE /api/links/{id})
function openDeleteModal(id) {
  const link = findLinkById(id);
  if (!link) return;
  currentDeleteLinkId = link.id;
  document.getElementById('deleteTargetCode').textContent = `${getDisplayHost()}/${link.shortCode}`;
  openModal('deleteModal');
}

document.getElementById('confirmDeleteBtn').addEventListener('click', async () => {
  if (currentDeleteLinkId === null) return;
  const targetId = currentDeleteLinkId;

  if (appConfig.demoMode) {
    links = links.filter((l) => String(l.id) !== String(targetId));
    saveLinksToLocal();
    renderAll();
    closeModal('deleteModal');
    showToast('Đã xóa liên kết (Demo)!', 'success');
    currentDeleteLinkId = null;
    return;
  }

  try {
    const res = await authFetch(`${getApiRoot()}/links/${targetId}`, {
      method: 'DELETE',
    });
    if (!res.ok) {
      const msg = await extractApiError(res, 'Không thể xóa liên kết.');
      showToast(msg, 'error');
      return;
    }

    await loadLinks(true);
    closeModal('deleteModal');
    showToast('Đã xóa liên kết khỏi SQL Server!', 'success');
    currentDeleteLinkId = null;
  } catch (err) {
    showToast(`Lỗi kết nối API: ${err.message}`, 'error');
  }
});

// ==================== SỰ KIỆN GIAO DIỆN ====================

document.getElementById('toggleAdvancedBtn').addEventListener('click', () => {
  const panel = document.getElementById('advancedOptionsPanel');
  const chevron = document.getElementById('advancedChevron');
  panel.classList.toggle('hidden');
  chevron.classList.toggle('rotate-180');
});

document.getElementById('resultCopyBtn').addEventListener('click', () => {
  const url = document.getElementById('resultShortUrl').textContent;
  copyToClipboard(url);
});

document.getElementById('resultQrBtn').addEventListener('click', () => {
  if (lastCreatedLinkId !== null) openAnalyticsModal(lastCreatedLinkId);
});

document.getElementById('resultVisitBtn').addEventListener('click', () => {
  if (lastCreatedLinkId !== null) visitShortLink(lastCreatedLinkId);
});

document.getElementById('resultShortUrl').addEventListener('click', (e) => {
  e.preventDefault();
  if (lastCreatedLinkId !== null) visitShortLink(lastCreatedLinkId);
});

document.getElementById('refreshListBtn').addEventListener('click', () => {
  loadLinks();
  showToast('Đã làm mới danh sách từ server!', 'info');
});

document.getElementById('customAliasInput').addEventListener('input', handleCreateAliasLiveInput);
document.getElementById('editShortCode').addEventListener('input', handleEditAliasLiveInput);

document.getElementById('applySuggestedAliasBtn').addEventListener('click', (e) => {
  const code = e.currentTarget.dataset.code;
  if (!code) return;
  document.getElementById('customAliasInput').value = code;
  document.getElementById('aliasErrorMsg').classList.add('hidden');
  document.getElementById('aliasSuggestionBox').classList.add('hidden');
  document.getElementById('customAliasInput').focus();
  handleCreateAliasLiveInput();
  showToast(`Đã điền mã gợi ý "${code}". Bấm "Rút gọn ngay" để tạo!`, 'info');
});

document.getElementById('jumpPageForm').addEventListener('submit', (e) => {
  e.preventDefault();
  const input = document.getElementById('jumpPageInput');
  const target = parseInt(input.value, 10);
  if (!isNaN(target) && target >= 1) {
    goToPage(target);
    input.value = '';
  }
});

document.getElementById('searchInput').addEventListener('input', () => {
  pagination.page = 1;
  const hintEl = document.getElementById('adminSearchHint');
  if (appConfig.demoMode) {
    if (hintEl) hintEl.classList.add('hidden');
    renderTable();
    return;
  }

  clearTimeout(searchDebounceTimer);
  searchDebounceTimer = null;
  const val = document.getElementById('searchInput').value.trim();

  // Áp dụng chung cho cả User và Admin: yêu cầu >= 2 ký tự khi đang gõ (tránh gửi truy vấn thừa cho 1 chữ cái) + debounce 450ms
  if (val.length === 1) {
    if (hintEl) hintEl.classList.remove('hidden');
    return;
  }
  if (hintEl) hintEl.classList.add('hidden');

  searchDebounceTimer = setTimeout(() => {
    searchDebounceTimer = null;
    loadLinks(true, false);
  }, 450);
});

document.getElementById('searchInput').addEventListener('keydown', (e) => {
  if (e.key !== 'Enter') return;
  e.preventDefault();
  pagination.page = 1;
  const hintEl = document.getElementById('adminSearchHint');
  if (hintEl) hintEl.classList.add('hidden');
  if (appConfig.demoMode) {
    renderTable();
    return;
  }
  clearTimeout(searchDebounceTimer);
  searchDebounceTimer = null;
  loadLinks(true, false);
});

document.getElementById('statusFilter').addEventListener('change', () => {
  pagination.page = 1;
  if (appConfig.demoMode) renderTable();
  else loadLinks(false, false);
});

document.getElementById('sortSelect').addEventListener('change', () => {
  pagination.page = 1;
  if (appConfig.demoMode) renderTable();
  else loadLinks(false, false);
});

// Tự đồng bộ lại số click khi người dùng quay lại tab sau khi bấm link rút gọn
window.addEventListener('focus', () => {
  if (!appConfig.demoMode) {
    loadLinks(true);
  }
});

// ==================== RÚT GỌN NHANH CHO KHÁCH VÃNG LAI ====================

document.getElementById('guestQuickShortenForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const input = document.getElementById('guestOriginalUrlInput');
  const errEl = document.getElementById('guestUrlErrorMsg');
  const submitBtn = document.getElementById('guestShortenSubmitBtn');
  const originalUrl = input.value.trim();

  errEl.classList.add('hidden');
  input.classList.remove('border-rose-400');

  if (!isValidHttpUrl(originalUrl)) {
    errEl.textContent = 'Vui lòng nhập URL hợp lệ bắt đầu bằng http:// hoặc https://';
    errEl.classList.remove('hidden');
    input.classList.add('border-rose-400');
    input.focus();
    return;
  }

  submitBtn.disabled = true;
  try {
    const res = await fetch(`${getApiRoot()}/links/public`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ originalUrl }),
    });

    if (!res.ok) {
      const msg = await extractApiError(res, 'Không thể rút gọn liên kết lúc này.');
      errEl.textContent = msg;
      errEl.classList.remove('hidden');
      showToast(msg, 'error');
      return;
    }

    const created = await res.json();
    const shortAnchor = document.getElementById('guestResultShortUrl');
    shortAnchor.textContent = created.shortUrl;
    shortAnchor.href = created.shortUrl;
    document.getElementById('guestResultOpenBtn').href = created.shortUrl;
    document.getElementById('guestResultOriginalUrl').textContent = created.originalUrl;
    document.getElementById('guestResultExpiresAt').textContent = formatDateVN(created.expiresAt);
    document.getElementById('guestResultBox').classList.remove('hidden');

    input.value = '';
    showToast('Đã tạo link rút gọn nhanh thành công!', 'success');
  } catch (err) {
    showToast(`Lỗi kết nối API: ${err.message}`, 'error');
  } finally {
    submitBtn.disabled = false;
  }
});

document.getElementById('guestResultCopyBtn').addEventListener('click', () => {
  const url = document.getElementById('guestResultShortUrl').textContent;
  if (url) copyToClipboard(url);
});

// ==================== SỰ KIỆN ĐĂNG NHẬP / ĐĂNG KÝ / ADMIN ====================

document.getElementById('openLoginBtn').addEventListener('click', () => openAuthModal('login'));
document.getElementById('openRegisterBtn').addEventListener('click', () => openAuthModal('register'));
document.getElementById('authTabLogin').addEventListener('click', () => switchAuthTab('login'));
document.getElementById('authTabRegister').addEventListener('click', () => switchAuthTab('register'));
document.getElementById('openAdminUsersBtn').addEventListener('click', openAdminUsersModal);

document.getElementById('adminUsersRefreshBtn').addEventListener('click', () => {
  loadAdminUsersPage(adminUsersPagination.page);
});

document.getElementById('adminUsersSearchInput').addEventListener('input', (e) => {
  adminUsersPagination.search = e.target.value.trim();
  adminUsersPagination.page = 1;
  clearTimeout(adminUsersSearchTimer);
  adminUsersSearchTimer = setTimeout(() => loadAdminUsersPage(1), 300);
});

document.getElementById('adminUsersPaginationButtons').addEventListener('click', (e) => {
  const btn = e.target.closest('[data-admin-user-page]');
  if (!btn || btn.disabled) return;
  const target = parseInt(btn.dataset.adminUserPage, 10);
  if (!isNaN(target) && target >= 1 && target <= adminUsersPagination.totalPages) {
    loadAdminUsersPage(target);
  }
});

document.getElementById('adminUsersJumpForm').addEventListener('submit', (e) => {
  e.preventDefault();
  const input = document.getElementById('adminUsersJumpInput');
  const target = parseInt(input.value, 10);
  if (!isNaN(target) && target >= 1) {
    const clamped = Math.max(1, Math.min(target, adminUsersPagination.totalPages || 1));
    loadAdminUsersPage(clamped);
    input.value = '';
  }
});

document.getElementById('logoutBtn').addEventListener('click', async () => {
  try {
    await fetch(`${getApiRoot()}/auth/logout`, {
      method: 'POST',
      credentials: 'include',
    });
  } catch {
    // Bỏ qua nếu mất mạng
  }
  clearAuthState(false);
  document.getElementById('createResultBox').classList.add('hidden');
  showToast('Đã đăng xuất thành công!', 'info');
});

document.getElementById('scopeAllBtn').addEventListener('click', () => {
  adminOnlyMine = false;
  pagination.page = 1;
  document.getElementById('scopeAllBtn').className = 'px-3 py-1 rounded-lg bg-white text-indigo-700 shadow-sm transition';
  document.getElementById('scopeMineBtn').className = 'px-3 py-1 rounded-lg text-slate-600 hover:text-slate-900 transition';
  updateAuthUI();
  loadLinks();
});

document.getElementById('scopeMineBtn').addEventListener('click', () => {
  adminOnlyMine = true;
  pagination.page = 1;
  document.getElementById('scopeMineBtn').className = 'px-3 py-1 rounded-lg bg-white text-indigo-700 shadow-sm transition';
  document.getElementById('scopeAllBtn').className = 'px-3 py-1 rounded-lg text-slate-600 hover:text-slate-900 transition';
  updateAuthUI();
  loadLinks();
});

const AUTH_LOCK_STORAGE_KEY = 'shortlink_auth_lock_until_v1';
const AUTH_BTN_ACTIVE_CLASS = 'w-full py-2.5 rounded-xl bg-indigo-600 hover:bg-indigo-700 text-white font-semibold text-sm shadow-sm transition';
const AUTH_BTN_LOCKED_CLASS = 'w-full py-2.5 rounded-xl bg-slate-300 text-slate-500 font-semibold text-sm cursor-not-allowed select-none transition';
let authRateLimitTimer = null;

function getAuthLockRemainingSeconds() {
  try {
    const raw = sessionStorage.getItem(AUTH_LOCK_STORAGE_KEY);
    if (!raw) return 0;
    const until = parseInt(raw, 10);
    if (isNaN(until)) return 0;
    const remainingMs = until - Date.now();
    if (remainingMs <= 0) {
      sessionStorage.removeItem(AUTH_LOCK_STORAGE_KEY);
      return 0;
    }
    return Math.ceil(remainingMs / 1000);
  } catch {
    return 0;
  }
}

function isAuthRateLimited() {
  return getAuthLockRemainingSeconds() > 0;
}

function syncAuthRateLimitUI() {
  const loginBtn = document.getElementById('loginSubmitBtn');
  const regBtn = document.getElementById('registerSubmitBtn');
  const loginErr = document.getElementById('loginErrorMsg');
  const regErr = document.getElementById('registerErrorMsg');
  if (!loginBtn || !regBtn) return;

  const remaining = getAuthLockRemainingSeconds();
  if (remaining > 0) {
    loginBtn.disabled = true;
    regBtn.disabled = true;
    loginBtn.className = AUTH_BTN_LOCKED_CLASS;
    regBtn.className = AUTH_BTN_LOCKED_CLASS;
    loginBtn.textContent = `Đăng nhập tạm khóa (${remaining}s)...`;
    regBtn.textContent = `Đăng ký tạm khóa (${remaining}s)...`;

    const lockMsg = `Bạn thao tác quá nhiều lần. Vui lòng thử lại sau ${remaining} giây.`;
    if (loginErr) {
      loginErr.textContent = lockMsg;
      loginErr.classList.remove('hidden');
    }
    if (regErr) {
      regErr.textContent = lockMsg;
      regErr.classList.remove('hidden');
    }

    if (!authRateLimitTimer) {
      authRateLimitTimer = setInterval(() => {
        if (getAuthLockRemainingSeconds() <= 0) {
          clearInterval(authRateLimitTimer);
          authRateLimitTimer = null;
        }
        syncAuthRateLimitUI();
      }, 1000);
    }
  } else {
    if (authRateLimitTimer) {
      clearInterval(authRateLimitTimer);
      authRateLimitTimer = null;
    }
    loginBtn.disabled = false;
    regBtn.disabled = false;
    loginBtn.className = AUTH_BTN_ACTIVE_CLASS;
    regBtn.className = AUTH_BTN_ACTIVE_CLASS;
    loginBtn.textContent = 'Đăng nhập';
    regBtn.textContent = 'Đăng ký tài khoản mới';

    if (loginErr && loginErr.textContent.includes('thử lại sau')) {
      loginErr.classList.add('hidden');
    }
    if (regErr && regErr.textContent.includes('thử lại sau')) {
      regErr.classList.add('hidden');
    }
  }
}

function startAuthRateLimitLock(retryAfterSeconds) {
  const seconds = Math.max(1, parseInt(retryAfterSeconds, 10) || 60);
  try {
    sessionStorage.setItem(AUTH_LOCK_STORAGE_KEY, String(Date.now() + seconds * 1000));
  } catch {
    // Bỏ qua nếu sessionStorage bị chặn
  }
  syncAuthRateLimitUI();
}

async function handleAuthErrorResponse(res, errEl, fallbackMessage) {
  let msg = fallbackMessage;
  let retrySeconds = 60;

  try {
    const data = await res.json();
    if (data?.message) msg = data.message;
    else if (data?.errors) {
      const firstKey = Object.keys(data.errors)[0];
      if (firstKey && Array.isArray(data.errors[firstKey]) && data.errors[firstKey][0]) {
        msg = data.errors[firstKey][0];
      }
    }
    if (data?.retryAfterSeconds) {
      retrySeconds = parseInt(data.retryAfterSeconds, 10) || 60;
    }
  } catch {
    // Fallback
  }

  if (res.status === 429) {
    const headerRetry = parseInt(res.headers.get('Retry-After') || '', 10);
    if (!isNaN(headerRetry) && headerRetry > 0) {
      retrySeconds = headerRetry;
    }
    startAuthRateLimitLock(retrySeconds);
    showToast(`Tạm khóa đăng nhập/đăng ký trong ${retrySeconds} giây do thao tác quá nhanh.`, 'error');
    return;
  }

  errEl.textContent = msg;
  errEl.classList.remove('hidden');
}

document.getElementById('loginForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  if (isAuthRateLimited()) {
    syncAuthRateLimitUI();
    return;
  }

  const identifier = document.getElementById('loginIdentifierInput').value.trim();
  const password = document.getElementById('loginPasswordInput').value;
  const errEl = document.getElementById('loginErrorMsg');
  const btn = document.getElementById('loginSubmitBtn');

  errEl.classList.add('hidden');
  btn.disabled = true;
  try {
    const res = await fetch(`${getApiRoot()}/auth/login`, {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ identifier, password }),
    });

    if (!res.ok) {
      await handleAuthErrorResponse(res, errEl, 'Đăng nhập thất bại.');
      return;
    }

    const data = await res.json();
    saveAuthState(data.user);
    closeModal('authModal');
    document.getElementById('loginPasswordInput').value = '';
    pagination.page = 1;
    await loadLinks();
    showToast(`Chào mừng @${data.user.username} (${data.user.role})!`, 'success');
  } catch (err) {
    errEl.textContent = `Lỗi kết nối: ${err.message}`;
    errEl.classList.remove('hidden');
  } finally {
    if (!isAuthRateLimited()) {
      btn.disabled = false;
    }
  }
});

document.getElementById('registerForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  if (isAuthRateLimited()) {
    syncAuthRateLimitUI();
    return;
  }

  const username = document.getElementById('regUsernameInput').value.trim();
  const email = document.getElementById('regEmailInput').value.trim();
  const password = document.getElementById('regPasswordInput').value;
  const errEl = document.getElementById('registerErrorMsg');
  const btn = document.getElementById('registerSubmitBtn');

  errEl.classList.add('hidden');
  btn.disabled = true;
  try {
    const res = await fetch(`${getApiRoot()}/auth/register`, {
      method: 'POST',
      credentials: 'include',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ username, email, password }),
    });

    if (!res.ok) {
      await handleAuthErrorResponse(res, errEl, 'Đăng ký thất bại.');
      return;
    }

    const data = await res.json();
    saveAuthState(data.user);
    closeModal('authModal');
    document.getElementById('regUsernameInput').value = '';
    document.getElementById('regEmailInput').value = '';
    document.getElementById('regPasswordInput').value = '';
    pagination.page = 1;
    await loadLinks();
    showToast(`Đăng ký thành công! Xin chào @${data.user.username}!`, 'success');
  } catch (err) {
    errEl.textContent = `Lỗi kết nối: ${err.message}`;
    errEl.classList.remove('hidden');
  } finally {
    if (!isAuthRateLimited()) {
      btn.disabled = false;
    }
  }
});

// Khởi chạy ứng dụng (an toàn với thuộc tính defer trên mọi trình duyệt)
async function initShortLinkApp() {
  if (typeof lucide !== 'undefined') {
    lucide.createIcons();
  }
  loadConfig();
  syncAuthRateLimitUI();
  await loadAuthState();
  if (authState.user || appConfig.demoMode) {
    await loadLinks();
    if (authState.user && !appConfig.demoMode) {
      startLiveSummarySync();
    }
  }
}

if (document.readyState === 'loading') {
  window.addEventListener('DOMContentLoaded', initShortLinkApp);
} else {
  initShortLinkApp();
}
