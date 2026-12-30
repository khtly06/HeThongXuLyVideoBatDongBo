(() => {
  "use strict";

  const DEFAULT_API_URL = "http://localhost:5137";
  const TRACKED_JOBS_KEY = "mediaflow.trackedJobs";
  const API_URL_KEY = "mediaflow.apiBaseUrl";
  const PAGE_SIZE = 10;
  const TERMINAL_STATUSES = new Set(["Completed", "Failed", "Cancelled"]);
  const STATUS_LABELS = {
    Pending: "Đang chờ",
    Processing: "Đang xử lý",
    Completed: "Hoàn thành",
    Failed: "Thất bại",
    Retry: "Chờ thử lại",
    Cancelled: "Đã hủy"
  };
  const TASK_LABELS = { Thumbnail: "Ảnh thu nhỏ", Metadata: "Thông tin video" };
  const API_ERROR_MESSAGES = {
    multipart_required: "Yêu cầu tải video bằng biểu mẫu multipart/form-data.",
    invalid_multipart: "Dữ liệu tải lên không đúng định dạng.",
    multiple_files_not_allowed: "Mỗi lần chỉ được tải lên một video.",
    file_required: "Vui lòng chọn tệp video cần tải lên.",
    empty_file: "Tệp video đang trống.",
    upload_too_large: "Video vượt quá dung lượng tải lên cho phép.",
    invalid_file_name: "Tên tệp không hợp lệ.",
    unsupported_video_format: "Định dạng video không được hỗ trợ. Hãy dùng MP4, MOV, AVI hoặc MKV.",
    invalid_pagination: "Thông tin phân trang không hợp lệ.",
    invalid_status: "Trạng thái lọc không hợp lệ.",
    invalid_task_type: "Loại tác vụ không hợp lệ.",
    unsupported_task_type: "Tác vụ này hiện chưa được hệ thống hỗ trợ.",
    invalid_sort_order: "Thứ tự sắp xếp không hợp lệ.",
    video_not_found: "Không tìm thấy video.",
    job_not_found: "Không tìm thấy tác vụ.",
    result_file_not_found: "Không tìm thấy tệp kết quả trong Storage."
  };
  const app = document.querySelector("#app-content");
  const pageNames = {
    dashboard: "Tổng quan",
    upload: "Tải video lên",
    videos: "Thư viện video",
    jobs: "Theo dõi tác vụ"
  };
  let apiBaseUrl = normalizeApiUrl(localStorage.getItem(API_URL_KEY) || DEFAULT_API_URL);
  let currentPage = 1;
  let videoSearch = "";
  let videoStatus = "";
  let activePolling = null;
  let uploadFile = null;
  let toastTimeouts = new Set();

  function normalizeApiUrl(value) {
    return String(value || DEFAULT_API_URL).trim().replace(/\/+$/, "");
  }

  function trackedJobIds() {
    try {
      const value = JSON.parse(localStorage.getItem(TRACKED_JOBS_KEY) || "[]");
      return Array.isArray(value) ? [...new Set(value.filter(id => typeof id === "string"))] : [];
    } catch {
      return [];
    }
  }

  function saveTrackedJobIds(ids) {
    localStorage.setItem(TRACKED_JOBS_KEY, JSON.stringify([...new Set(ids)]));
  }

  function trackJob(id) {
    if (!id) return;
    saveTrackedJobIds([id, ...trackedJobIds()]);
  }

  function stopPolling() {
    if (activePolling) {
      clearInterval(activePolling);
      activePolling = null;
    }
  }

  function startPolling(callback, interval = 3000) {
    stopPolling();
    activePolling = setInterval(() => {
      if (!document.hidden) callback();
    }, interval);
  }

  async function api(path, options = {}) {
    let response;
    try {
      response = await fetch(`${apiBaseUrl}${path}`, {
        ...options,
        headers: {
          ...(options.body instanceof FormData ? {} : { Accept: "application/json" }),
          ...options.headers
        }
      });
    } catch (cause) {
      const error = new Error("Không thể kết nối đến Media API.");
      error.status = 0;
      error.cause = cause;
      throw error;
    }
    if (!response.ok) {
      let detail = `Máy chủ trả về lỗi HTTP ${response.status}.`;
      try {
        const problem = await response.json();
        detail = API_ERROR_MESSAGES[problem.code]
          || `Không thể hoàn tất yêu cầu (HTTP ${response.status}).`;
      } catch {
        // Keep the HTTP status message if the server did not return Problem Details.
      }
      const error = new Error(detail);
      error.status = response.status;
      throw error;
    }
    if (response.status === 204) return null;
    return response.json();
  }

  function escapeHtml(value) {
    return String(value ?? "").replace(/[&<>"']/g, character => ({
      "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;"
    })[character]);
  }

  function formatBytes(bytes) {
    const size = Number(bytes);
    if (!Number.isFinite(size) || size < 0) return "—";
    if (size < 1024) return `${size} B`;
    const units = ["KB", "MB", "GB", "TB"];
    let value = size / 1024;
    let index = 0;
    while (value >= 1024 && index < units.length - 1) {
      value /= 1024;
      index += 1;
    }
    return `${value.toLocaleString("vi-VN", { maximumFractionDigits: 1 })} ${units[index]}`;
  }

  function formatDate(value) {
    if (!value) return "Chưa có";
    const date = new Date(value);
    return Number.isNaN(date.getTime())
      ? "—"
      : new Intl.DateTimeFormat("vi-VN", { dateStyle: "medium", timeStyle: "short" }).format(date);
  }

  function formatDuration(seconds) {
    if (seconds == null || !Number.isFinite(Number(seconds))) return "Chưa có";
    const total = Math.max(0, Math.floor(Number(seconds)));
    const hours = Math.floor(total / 3600);
    const minutes = Math.floor((total % 3600) / 60);
    const remainder = total % 60;
    return hours ? `${hours}:${String(minutes).padStart(2, "0")}:${String(remainder).padStart(2, "0")}`
      : `${minutes}:${String(remainder).padStart(2, "0")}`;
  }

  function statusBadge(status) {
    const className = String(status || "").toLowerCase();
    return `<span class="status status-${escapeHtml(className)}">${escapeHtml(STATUS_LABELS[status] || status || "Chưa có tác vụ")}</span>`;
  }

  function loading(message = "Đang tải dữ liệu từ Media API…") {
    app.innerHTML = `<div class="loading"><div><div class="spinner"></div>${escapeHtml(message)}</div></div>`;
  }

  function showError(error, retryAction = "retry-page") {
    const description = error.status === 0
      ? "Không thể kết nối Media API. Hãy kiểm tra API đang chạy và địa chỉ kết nối."
      : error.message;
    app.innerHTML = `<div class="error-panel"><strong>Không tải được dữ liệu</strong>${escapeHtml(description)}<div style="margin-top:14px"><button class="button button-quiet" data-action="${retryAction}">Thử lại</button></div></div>`;
    updateConnection(false);
  }

  function showToast(message, type = "success") {
    const toast = document.createElement("div");
    toast.className = `toast${type === "error" ? " error" : ""}`;
    toast.textContent = message;
    document.querySelector("#toast-region").append(toast);
    const timeout = setTimeout(() => {
      toast.remove();
      toastTimeouts.delete(timeout);
    }, 4500);
    toastTimeouts.add(timeout);
  }

  function updateConnection(online, message) {
    const dot = document.querySelector("#connection-dot");
    dot.className = `connection-dot ${online ? "online" : "offline"}`;
    document.querySelector("#connection-label").textContent = online ? "API đang hoạt động" : "Không kết nối được";
    document.querySelector("#connection-address").textContent = message || apiBaseUrl;
  }

  async function checkConnection() {
    try {
      await api("/health");
      updateConnection(true, apiBaseUrl);
    } catch {
      updateConnection(false);
    }
  }

  function setPageChrome(page, crumb) {
    document.querySelector("#page-crumb").textContent = crumb || pageNames[page] || "Chi tiết";
    document.querySelectorAll("[data-nav]").forEach(link => {
      link.classList.toggle("active", link.dataset.nav === page);
    });
  }

  function route() {
    stopPolling();
    uploadFile = null;
    const hash = decodeURIComponent(location.hash.slice(1) || "dashboard");
    const [page, id] = hash.split("/");
    setPageChrome(page, pageNames[page]);
    if (page === "dashboard") return renderDashboard();
    if (page === "upload") return renderUpload();
    if (page === "videos") return renderVideos();
    if (page === "video" && id) return renderVideoDetail(id);
    if (page === "jobs") return renderJobs();
    if (page === "job" && id) return renderJobDetail(id);
    location.hash = "#dashboard";
  }

  async function renderDashboard() {
    loading();
    try {
      const [summary, videos] = await Promise.all([
        api("/dashboard/summary"),
        api("/videos?page=1&pageSize=5&sortOrder=desc")
      ]);
      updateConnection(true);
      document.querySelector("#sidebar-video-count").textContent = summary.totalVideos;
      app.innerHTML = `
        <div class="page-heading">
          <div><span class="eyebrow">TỔNG QUAN HỆ THỐNG</span><h1>Xin chào, chào mừng trở lại</h1><p>Theo dõi video và tiến trình xử lý của hệ thống theo thời gian thực.</p></div>
          <a class="button button-primary" href="#upload">＋ Tải video mới</a>
        </div>
        <section class="stat-grid" aria-label="Thống kê hệ thống">
          ${statCard("Tổng video", summary.totalVideos, "Video đã tải lên", "teal", "▤")}
          ${statCard("Tổng tác vụ", summary.totalJobs, "Yêu cầu xử lý", "blue", "◷")}
          ${statCard("Đang chờ", summary.pendingJobs, "Chờ Worker tiếp nhận", "amber", "Ⅱ")}
          ${statCard("Đang xử lý", summary.processingJobs, "Worker đang thực hiện", "blue", "◌")}
          ${statCard("Hoàn thành", summary.completedJobs, "Đã có kết quả", "teal", "✓")}
          ${statCard("Thất bại", summary.failedJobs, "Cần kiểm tra lại", "red", "!")}
        </section>
        <section class="section-card">
          <div class="section-header"><div><h2>Video mới tải lên</h2><p>Dữ liệu mới nhất từ thư viện</p></div><a class="text-button" href="#videos">Xem toàn bộ →</a></div>
          ${videoTable(videos.items, { compact: true })}
        </section>`;
    } catch (error) {
      showError(error);
    }
  }

  function statCard(label, value, caption, color, icon) {
    return `<article class="stat-card ${color}"><span class="stat-label">${escapeHtml(label)}</span><span class="stat-value">${Number(value) || 0}</span><span class="stat-caption">${escapeHtml(caption)}</span><span aria-hidden="true" style="position:absolute;right:14px;top:13px;color:#a7b4c0;font-size:14px">${icon}</span></article>`;
  }

  function videoTable(items, options = {}) {
    if (!items?.length) {
      return `<div class="empty-panel"><strong>Chưa có video nào</strong>Tải video đầu tiên lên để bắt đầu xử lý.<div style="margin-top:13px"><a class="button button-primary" href="#upload">Tải video lên</a></div></div>`;
    }
    const rows = items.map(video => `
      <tr>
        <td><div class="file-cell"><span class="file-icon">▤</span><span class="file-name" title="${escapeHtml(video.originalFileName)}">${escapeHtml(video.originalFileName)}<small class="file-subtitle">${escapeHtml(video.id)}</small></span></div></td>
        <td>${escapeHtml((video.fileExtension || "").replace(".", "").toUpperCase())}</td>
        <td>${formatBytes(video.fileSize)}</td>
        ${options.compact ? "" : `<td>${formatDate(video.createdAt)}</td>`}
        <td>${video.latestJobStatus ? statusBadge(video.latestJobStatus) : `<span class="status">Chưa xử lý</span>`}</td>
        <td class="table-actions"><a class="text-button" href="#video/${encodeURIComponent(video.id)}">Chi tiết →</a></td>
      </tr>`).join("");
    return `<div class="data-table-wrap"><table class="data-table"><thead><tr><th>TÊN VIDEO</th><th>ĐỊNH DẠNG</th><th>DUNG LƯỢNG</th>${options.compact ? "" : "<th>NGÀY TẢI LÊN</th>"}<th>TRẠNG THÁI</th><th></th></tr></thead><tbody>${rows}</tbody></table></div>`;
  }

  async function renderVideos(page = currentPage) {
    videoSearch = document.querySelector("#video-search")?.value.trim() ?? videoSearch;
    videoStatus = document.querySelector("#video-status")?.value ?? videoStatus;
    currentPage = page;
    loading();
    const search = videoSearch;
    const status = videoStatus;
    const params = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE), sortOrder: "desc" });
    if (status) params.set("status", status);
    if (search) params.set("search", search);
    try {
      const result = await api(`/videos?${params}`);
      updateConnection(true);
      document.querySelector("#sidebar-video-count").textContent = result.totalCount;
      app.innerHTML = `
        <div class="page-heading"><div><span class="eyebrow">THƯ VIỆN MEDIA</span><h1>Video của bạn</h1><p>Danh sách video đã được lưu trong hệ thống. Chọn một video để xem thông tin và tạo tác vụ.</p></div><a class="button button-primary" href="#upload">＋ Tải video lên</a></div>
        <section class="section-card">
          <div class="section-header"><div><h2>Danh sách video</h2><p>${result.totalCount} video trong hệ thống</p></div>
            <div class="toolbar"><input class="input search" id="video-search" type="search" placeholder="Tìm theo tên file…" value="${escapeHtml(search)}" aria-label="Tìm video theo tên"><select class="select filter-select" id="video-status" aria-label="Lọc theo trạng thái"><option value="">Tất cả trạng thái</option>${["Pending","Processing","Completed","Failed","Retry"].map(value => `<option value="${value}" ${status === value ? "selected" : ""}>${STATUS_LABELS[value]}</option>`).join("")}</select></div>
          </div>
          ${result.items.length ? videoTable(result.items) : `<div class="empty-panel"><strong>${search || status ? "Không tìm thấy video phù hợp" : "Chưa có video nào"}</strong>${search || status ? "Thử thay đổi nội dung tìm kiếm hoặc bộ lọc." : "Tải video đầu tiên lên để bắt đầu."}</div>`}
          <div class="table-footer"><span>Trang ${result.page} / ${Math.max(result.totalPages, 1)} · ${result.totalCount} kết quả</span><div class="pagination"><button data-page="${Math.max(1, page - 1)}" ${page <= 1 ? "disabled" : ""} aria-label="Trang trước">‹</button><button data-page="${page + 1}" ${page >= result.totalPages ? "disabled" : ""} aria-label="Trang sau">›</button></div></div>
        </section>`;
      document.querySelector("#video-search").addEventListener("input", debounce(event => {
        videoSearch = event.target.value;
        renderVideos(1).then(() => {
          const nextSearch = document.querySelector("#video-search");
          if (nextSearch) {
            nextSearch.focus();
            nextSearch.setSelectionRange(videoSearch.length, videoSearch.length);
          }
        });
      }, 250));
      document.querySelector("#video-status").addEventListener("change", event => {
        videoStatus = event.target.value;
        renderVideos(1);
      });
    } catch (error) {
      showError(error);
    }
  }

  function debounce(callback, delay) {
    let timer;
    return (...args) => {
      clearTimeout(timer);
      timer = setTimeout(() => callback(...args), delay);
    };
  }

  function renderUpload() {
    app.innerHTML = `
      <div class="page-heading"><div><span class="eyebrow">THÊM VÀO THƯ VIỆN</span><h1>Tải video lên</h1><p>Video được lưu an toàn vào Storage và thông tin được ghi vào PostgreSQL.</p></div></div>
      <div class="upload-layout">
        <section class="upload-card">
          <div class="dropzone" id="dropzone" role="button" tabindex="0" aria-label="Chọn hoặc thả tệp video">
            <div class="upload-symbol">↑</div><h2>Kéo thả video vào đây</h2><p>hoặc chọn tệp từ thiết bị của bạn</p><button class="button button-quiet" id="choose-file" type="button">Chọn video</button>
            <input class="file-picker" id="file-picker" type="file" accept="video/mp4,video/quicktime,video/x-msvideo,video/x-matroska,.mp4,.mov,.avi,.mkv">
          </div>
          <div class="selected-file" id="selected-file"><div class="file-info"><span class="file-icon">▤</span><div><strong id="selected-name"></strong><small id="selected-size"></small></div></div><button class="icon-button" id="remove-file" type="button" aria-label="Bỏ chọn video">×</button></div>
          <div class="upload-actions"><button class="button button-primary" id="upload-button" type="button" disabled>↑ Tải video lên</button></div>
          <div id="upload-message"></div>
        </section>
        <aside class="info-card"><h3>Định dạng được hỗ trợ</h3><ul class="info-list"><li><span class="info-check">✓</span>MP4, MOV, AVI và MKV</li><li><span class="info-check">✓</span>Tối đa 500 MB mỗi video (giới hạn API)</li><li><span class="info-check">✓</span>Tên lưu trữ được hệ thống tạo an toàn</li><li><span class="info-check">✓</span>Metadata sẽ có sau khi tạo tác vụ tương ứng</li></ul><div class="notice">Tải lên chỉ lưu video. Hãy mở trang chi tiết sau khi tải xong để tạo tác vụ ảnh thu nhỏ hoặc trích xuất thông tin.</div></aside>
      </div>`;
    const input = document.querySelector("#file-picker");
    const dropzone = document.querySelector("#dropzone");
    document.querySelector("#choose-file").addEventListener("click", () => input.click());
    dropzone.addEventListener("keydown", event => {
      if (event.key === "Enter" || event.key === " ") {
        event.preventDefault();
        input.click();
      }
    });
    input.addEventListener("change", () => setUploadFile(input.files[0]));
    for (const eventName of ["dragenter", "dragover"]) {
      dropzone.addEventListener(eventName, event => {
        event.preventDefault();
        dropzone.classList.add("dragover");
      });
    }
    for (const eventName of ["dragleave", "drop"]) {
      dropzone.addEventListener(eventName, event => {
        event.preventDefault();
        dropzone.classList.remove("dragover");
      });
    }
    dropzone.addEventListener("drop", event => setUploadFile(event.dataTransfer.files[0]));
    document.querySelector("#remove-file").addEventListener("click", () => {
      input.value = "";
      setUploadFile(null);
    });
    document.querySelector("#upload-button").addEventListener("click", uploadSelectedFile);
  }

  function setUploadFile(file) {
    uploadFile = file || null;
    const selected = document.querySelector("#selected-file");
    if (!selected) return;
    selected.classList.toggle("visible", Boolean(file));
    document.querySelector("#upload-button").disabled = !file;
    if (file) {
      document.querySelector("#selected-name").textContent = file.name;
      document.querySelector("#selected-size").textContent = formatBytes(file.size);
    }
  }

  async function uploadSelectedFile() {
    if (!uploadFile) return;
    const button = document.querySelector("#upload-button");
    const message = document.querySelector("#upload-message");
    const form = new FormData();
    form.append("file", uploadFile);
    button.disabled = true;
    button.innerHTML = `<span class="spinner" style="width:13px;height:13px;margin:0;border-width:2px"></span> Đang tải lên…`;
    message.innerHTML = "";
    try {
      const video = await api("/videos", { method: "POST", body: form });
      showToast("Video đã được tải lên và lưu thành công.");
      location.hash = `#video/${encodeURIComponent(video.id)}`;
    } catch (error) {
      message.innerHTML = `<div class="notice warning">${escapeHtml(error.message)}</div>`;
      button.disabled = false;
      button.textContent = "↑ Tải video lên";
    }
  }

  async function renderVideoDetail(videoId) {
    loading();
    try {
      const video = await api(`/videos/${encodeURIComponent(videoId)}`);
      updateConnection(true);
      setPageChrome("videos", video.originalFileName);
      app.innerHTML = `
        <div class="page-heading"><div><span class="eyebrow">CHI TIẾT MEDIA</span><h1>${escapeHtml(video.originalFileName)}</h1><p>Thông tin lưu trữ, kết quả xử lý và các tác vụ của video.</p></div><a class="button button-quiet" href="#videos">← Quay lại thư viện</a></div>
        <section class="detail-grid">
          <article class="detail-card"><h2>Thông tin video</h2><dl class="detail-list">
            <dt>Tên tệp</dt><dd>${escapeHtml(video.originalFileName)}</dd>
            <dt>Định dạng</dt><dd>${escapeHtml((video.fileExtension || "").replace(".", "").toUpperCase())} · ${escapeHtml(video.contentType)}</dd>
            <dt>Dung lượng</dt><dd>${formatBytes(video.fileSize)}</dd>
            <dt>Thời lượng</dt><dd>${formatDuration(video.duration)}</dd>
            <dt>Kích thước khung hình</dt><dd>${video.width && video.height ? `${video.width} × ${video.height}` : "Chưa có metadata"}</dd>
            <dt>Ngày tải lên</dt><dd>${formatDate(video.createdAt)}</dd>
            <dt>Video ID</dt><dd>${escapeHtml(video.id)}</dd>
          </dl></article>
          <article class="detail-card"><h2>Kết quả xử lý</h2>${renderResults(video)}</article>
        </section>
        <section class="section-card">
          <div class="section-header"><div><h2>Tác vụ xử lý</h2><p>${video.jobs.length} tác vụ đã ghi nhận</p></div><div class="toolbar"><button class="button button-quiet" data-create-task="Thumbnail">▧ Tạo ảnh thu nhỏ</button><button class="button button-primary" data-create-task="Metadata">＋ Trích xuất metadata</button></div></div>
          ${renderVideoJobs(video.jobs)}
        </section>`;
      if (video.jobs.some(job => !TERMINAL_STATUSES.has(job.status))) {
        startPolling(() => renderVideoDetail(videoId));
      } else {
        stopPolling();
      }
    } catch (error) {
      showError(error);
    }
  }

  function renderResults(video) {
    const results = video.jobs.flatMap(job => job.results || []);
    if (!results.length) return `<div class="empty-panel"><strong>Chưa có kết quả</strong>Kết quả sẽ xuất hiện sau khi tác vụ hoàn tất và được lưu.</div>`;
    return `<div class="result-list">${results.map(result => {
      if (result.resultType === "Thumbnail" && result.outputFilePath) {
        return `<div class="result-card"><h3>Ảnh thu nhỏ · ${formatDate(result.createdAt)}</h3><img class="thumbnail" loading="lazy" src="${apiBaseUrl}/videos/${encodeURIComponent(video.id)}/results/${encodeURIComponent(result.id)}/file" alt="Ảnh thu nhỏ của ${escapeHtml(video.originalFileName)}" onerror="this.replaceWith(Object.assign(document.createElement('div'),{className:'notice warning',textContent:'Tệp ảnh thu nhỏ hiện không truy cập được.'}))"></div>`;
      }
      if (result.resultType === "Metadata" && result.resultData) {
        return `<div class="result-card"><h3>Metadata · ${formatDate(result.createdAt)}</h3>${renderMetadata(result.resultData)}</div>`;
      }
      return `<div class="result-card"><h3>${escapeHtml(result.resultType)} · ${formatDate(result.createdAt)}</h3><p class="muted">Kết quả đã lưu.</p></div>`;
    }).join("")}</div>`;
  }

  function renderMetadata(json) {
    let metadata;
    try {
      metadata = JSON.parse(json);
    } catch {
      return `<div class="notice warning">Metadata trong Database không đúng định dạng JSON.</div>`;
    }
    const get = name => {
      const key = Object.keys(metadata).find(candidate =>
        candidate.toLowerCase() === name.toLowerCase());
      return key === undefined ? undefined : metadata[key];
    };
    const duration = get("durationSeconds");
    const width = get("width");
    const height = get("height");
    const fileSize = get("fileSizeBytes");
    const fields = [
      ["Thời lượng", duration == null ? null : formatDuration(duration)],
      ["Độ phân giải", width && height ? `${width} × ${height}` : null],
      ["Tốc độ khung hình", get("frameRate")],
      ["Định dạng", get("format")],
      ["Codec video", get("videoCodec")],
      ["Codec âm thanh", get("audioCodec")],
      ["Dung lượng tệp", fileSize == null ? null : formatBytes(fileSize)]
    ].filter(([, value]) => value !== null && value !== undefined && value !== "");
    if (!fields.length) return `<div class="empty-panel">Chưa có trường metadata.</div>`;
    return `<dl class="metadata-grid">${fields.map(([label, value]) => `<div class="metadata-item"><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}</dd></div>`).join("")}</dl>`;
  }

  function renderVideoJobs(jobs) {
    if (!jobs.length) return `<div class="empty-panel"><strong>Video chưa có tác vụ</strong>Tạo tác vụ để Worker xử lý video bất đồng bộ.</div>`;
    return `<div class="job-list" style="padding:12px">${jobs.map(jobCard).join("")}</div>`;
  }

  function jobCard(job, options = {}) {
    const progress = Math.min(100, Math.max(0, Number(job.progress) || 0));
    return `<article class="job-card">
      <div class="job-card-header"><div><a class="job-id" href="#job/${encodeURIComponent(job.id)}">${escapeHtml(job.id)}</a><div class="job-type">${escapeHtml(TASK_LABELS[job.taskType] || job.taskType)} · ${escapeHtml(job.taskType)}</div></div>${statusBadge(job.status)}</div>
      <div class="progress-track" role="progressbar" aria-valuenow="${progress}" aria-valuemin="0" aria-valuemax="100" aria-label="Tiến độ ${progress}%"><div class="progress-bar" style="width:${progress}%"></div></div>
      <div class="job-meta"><span>Tiến độ<strong>${progress}%</strong></span><span>Lần thử<strong>${job.attemptCount}/${job.maxAttempts}</strong></span><span>Tạo lúc<strong>${formatDate(job.createdAt)}</strong></span></div>
      <div class="job-meta" style="margin-top:9px"><span>Bắt đầu<strong>${formatDate(job.startedAt)}</strong></span><span>Hoàn thành<strong>${formatDate(job.completedAt)}</strong></span><span>Video<strong><a class="text-button" href="#video/${encodeURIComponent(job.videoId)}">Xem video →</a></strong></span></div>
      ${job.errorMessage ? `<div class="job-error"><strong>Lỗi:</strong> ${escapeHtml(job.errorMessage)}</div>` : ""}
      ${options.results ? `<div class="job-results-link">${job.results?.length ? `<span class="muted">Đã lưu ${job.results.length} kết quả · xem ở trang chi tiết video.</span>` : `<span class="muted">Chưa có kết quả trong Database.</span>`}</div>` : ""}
    </article>`;
  }

  async function createJob(videoId, taskType) {
    const buttons = document.querySelectorAll("[data-create-task]");
    buttons.forEach(button => { button.disabled = true; });
    try {
      const job = await api(`/videos/${encodeURIComponent(videoId)}/jobs`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ taskType })
      });
      trackJob(job.id);
      showToast(`${TASK_LABELS[taskType]} đã được đưa vào hàng đợi.`);
      location.hash = `#job/${encodeURIComponent(job.id)}`;
    } catch (error) {
      buttons.forEach(button => { button.disabled = false; });
      showToast(error.message, "error");
    }
  }

  async function renderJobs() {
    loading();
    const ids = trackedJobIds();
    if (!ids.length) {
      app.innerHTML = `<div class="page-heading"><div><span class="eyebrow">TÁC VỤ BẤT ĐỒNG BỘ</span><h1>Theo dõi tác vụ</h1><p>Trạng thái được lấy trực tiếp từ Database qua Media API.</p></div></div><div class="empty-panel"><strong>Chưa có tác vụ đang theo dõi</strong>Tạo tác vụ từ trang chi tiết video hoặc nhập Job ID để theo dõi.<div style="margin-top:14px"><a class="button button-primary" href="#videos">Mở thư viện video</a></div></div>${jobTrackForm()}`;
      bindJobTrackForm();
      return;
    }
    try {
      const jobs = await Promise.all(ids.map(async id => {
        try { return await api(`/jobs/${encodeURIComponent(id)}`); }
        catch (error) { return { id, lookupError: error.message, status: error.status === 404 ? "NotFound" : "Unavailable" }; }
      }));
      updateConnection(true);
      const active = jobs.some(job =>
        !job.lookupError && job.status && !TERMINAL_STATUSES.has(job.status));
      app.innerHTML = `
        <div class="page-heading"><div><span class="eyebrow">TÁC VỤ BẤT ĐỒNG BỘ</span><h1>Theo dõi tác vụ</h1><p>${active ? "Đang tự động cập nhật trạng thái mỗi 3 giây." : "Các trạng thái hiển thị được đọc trực tiếp từ Media API."}</p></div></div>
        ${jobTrackForm()}
        <section class="job-list">        ${jobs.map(job => job.lookupError
          ? `<article class="job-card"><div class="job-card-header"><span class="job-id">${escapeHtml(job.id)}</span><span class="status">Không tìm thấy</span></div><div class="job-error">${escapeHtml(job.lookupError)}</div></article>`
          : jobCard(job, { results: true })).join("")}</section>`;
      bindJobTrackForm();
      if (active) startPolling(renderJobs);
      else stopPolling();
    } catch (error) {
      showError(error);
    }
  }

  function jobTrackForm() {
    return `<form class="job-track-form" id="job-track-form"><input class="input" id="job-id-input" type="text" inputmode="text" placeholder="Dán Job ID để theo dõi…" aria-label="Job ID"><button class="button button-quiet" type="submit">Theo dõi Job</button></form>`;
  }

  function bindJobTrackForm() {
    document.querySelector("#job-track-form")?.addEventListener("submit", async event => {
      event.preventDefault();
      const id = document.querySelector("#job-id-input").value.trim();
      if (!/^[0-9a-f]{8}-[0-9a-f]{4}-[1-8][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i.test(id)) {
        showToast("Job ID không đúng định dạng UUID.", "error");
        return;
      }
      try {
        await api(`/jobs/${encodeURIComponent(id)}`);
        trackJob(id);
        await renderJobs();
      } catch (error) {
        showToast(error.message, "error");
      }
    });
  }

  async function renderJobDetail(jobId) {
    loading();
    try {
      const job = await api(`/jobs/${encodeURIComponent(jobId)}`);
      trackJob(job.id);
      updateConnection(true);
      setPageChrome("jobs", "Chi tiết tác vụ");
      app.innerHTML = `
        <div class="page-heading"><div><span class="eyebrow">CHI TIẾT TÁC VỤ</span><h1>${escapeHtml(TASK_LABELS[job.taskType] || job.taskType)}</h1><p>Job ID: ${escapeHtml(job.id)}</p></div><a class="button button-quiet" href="#jobs">← Danh sách tác vụ</a></div>
        <section class="job-list">${jobCard(job, { results: true })}</section>
        <div style="margin-top:13px"><a class="text-button" href="#video/${encodeURIComponent(job.videoId)}">Mở chi tiết video →</a></div>`;
      if (!TERMINAL_STATUSES.has(job.status)) {
        startPolling(() => renderJobDetail(jobId));
      } else {
        stopPolling();
      }
    } catch (error) {
      showError(error);
    }
  }

  document.addEventListener("click", event => {
    const pageButton = event.target.closest("[data-page]");
    if (pageButton && !pageButton.disabled) {
      const next = Number(pageButton.dataset.page);
      if (next === currentPage + 1) currentPage = next;
      renderVideos(next);
      return;
    }
    const taskButton = event.target.closest("[data-create-task]");
    if (taskButton) {
      const match = location.hash.match(/^#video\/([^/?]+)/);
      if (match) createJob(decodeURIComponent(match[1]), taskButton.dataset.createTask);
      return;
    }
    if (event.target.closest('[data-action="retry-page"]')) route();
  });

  document.querySelector("#refresh-page").addEventListener("click", () => {
    if (location.hash.startsWith("#videos")) currentPage = 1;
    route();
  });

  const settingsDialog = document.querySelector("#settings-dialog");
  document.querySelector("#open-settings").addEventListener("click", () => {
    document.querySelector("#api-base-url").value = apiBaseUrl;
    settingsDialog.showModal();
  });
  document.querySelector("#settings-form").addEventListener("submit", async event => {
    event.preventDefault();
    if (event.submitter?.value === "cancel") {
      settingsDialog.close();
      return;
    }
    const value = normalizeApiUrl(document.querySelector("#api-base-url").value);
    try {
      apiBaseUrl = value;
      await api("/health");
      localStorage.setItem(API_URL_KEY, apiBaseUrl);
      updateConnection(true);
      settingsDialog.close();
      showToast("Đã lưu địa chỉ Media API.");
      route();
    } catch (error) {
      apiBaseUrl = normalizeApiUrl(localStorage.getItem(API_URL_KEY) || DEFAULT_API_URL);
      document.querySelector("#api-base-url").value = value;
      showToast(`Không thể kết nối API tại địa chỉ này: ${error.message}`, "error");
    }
  });

  window.addEventListener("hashchange", route);
  window.addEventListener("beforeunload", stopPolling);
  checkConnection();
  route();
})();
