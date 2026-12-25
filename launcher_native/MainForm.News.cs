using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TbaLauncher
{
    internal sealed partial class MainForm
    {
        private string CurrentCentralUrl
        {
            get
            {
                var c = _centralBox == null ? "" : _centralBox.Text.Trim().TrimEnd('/');
                return c == "" ? DefaultCentral : c;
            }
        }

        /// <summary>公告刷新不能阻塞更新/启动/退出；失败静默，不写已读。</summary>
        private async Task RefreshNewsAsync(bool allowPopup)
        {
            if (_newsBusy || _closing) return;
            _newsBusy = true;
            try
            {
                var service = new NewsService(_http, CurrentCentralUrl, DebugLog);
                var items = await service.FetchListAsync();
                if (_closing || items == null) return;

                _newsItems.Clear();
                _newsItems.AddRange(items);
                _newsPending.Clear();
                if (!_newsStore.Initialized)
                {
                    if (_newsItems.Count == 0)
                    {
                        _newsStore.Initialized = true;
                        _newsStore.Save(NewsStatePath);
                        _newsUnreadCount = 0;
                        return;
                    }
                    var latest = _newsItems.OrderByDescending(n => n.PublishedAt).First();
                    _newsPending.Add(latest);
                    _newsUnreadCount = 0;
                }
                else
                {
                    foreach (var n in _newsItems)
                        if (!_newsStore.IsRead(n.Id)) _newsPending.Add(n);
                    _newsUnreadCount = _newsPending.Count;
                }
                // 自动弹窗需要完整正文；列表通常不返回 body，先取最新一条的详情。
                if (_newsPending.Count > 0)
                {
                    var latestPending = _newsPending.OrderByDescending(n => n.PublishedAt).First();
                    if (string.IsNullOrEmpty(latestPending.Body))
                    {
                        var body = await LoadNewsBodyAsync(latestPending);
                        if (!_closing && !string.IsNullOrEmpty(body)) latestPending.Body = body;
                    }
                }
                if (_newsPending.Count > 0) TryShowPendingNews();
            }
            catch (Exception ex) { DebugLog("news refresh: " + ex.Message); }
            finally
            {
                _newsBusy = false;
                if (!_closing) TryShowPendingNews();
                if (!_closing) Invalidate();
            }
        }

        /// <summary>游戏运行中只保留待展示；关闭游戏或下次启动再弹。</summary>
        private void TryShowPendingNews()
        {
            if (_closing || _newsPending.Count == 0 || _busy || _confirmOpen || _inviteModalOpen ||
                _versionOpen || _newsPopupOpen || IsGameRunning()) return;
            var items = _newsPending.ToList();
            var latest = items.OrderByDescending(n => n.PublishedAt).First();
            _newsPopupOpen = true;
            try
            {
                var viewAll = false;
                using (var popup = new NewsPopupForm(latest, items.Count))
                {
                    popup.ShowDialog(this);
                    viewAll = popup.ViewAll;
                }
                if (_closing) return;
                MarkNewsRead();
                if (viewAll) OpenNewsList();
            }
            catch (Exception ex)
            {
                DebugLog("news popup: " + ex);
            }
            finally
            {
                if (!_closing) _newsPopupOpen = false;
                Invalidate();
            }
        }

        private void MarkNewsRead()
        {
            if (_newsStore == null) return;
            if (!_newsStore.Initialized)
            {
                // 首次没有基线：只展示最新一条，但把当前列表全部记为已读。
                _newsStore.MarkAll(_newsItems.Select(n => n.Id));
                _newsStore.Initialized = true;
            }
            else
            {
                _newsStore.MarkAll(_newsPending.Select(n => n.Id));
            }
            _newsStore.Save(NewsStatePath);
            _newsPending.Clear();
            _newsUnreadCount = 0;
            _newsPopupOpen = false;
            Invalidate();
        }

        private void MarkAllNewsRead()
        {
            if (_newsStore == null || _newsItems.Count == 0) return;
            _newsStore.MarkAll(_newsItems.Select(n => n.Id));
            _newsStore.Initialized = true;
            _newsStore.Save(NewsStatePath);
            _newsPending.Clear();
            _newsUnreadCount = 0;
            _newsPopupOpen = false;
            Invalidate();
        }

        private async void OpenNewsList()
        {
            if (_newsItems.Count == 0 && !_newsBusy)
                await RefreshNewsAsync(false);
            if (_closing) return;
            MarkAllNewsRead();
            using (var form = new NewsForm(_newsItems.ToList(), LoadNewsBodyAsync))
            {
                form.ShowDialog(this);
            }
            if (!_closing)
            {
                Invalidate();
                TryShowPendingNews();
            }
        }

        private async Task<string> LoadNewsBodyAsync(NewsItem item)
        {
            if (item == null) return null;
            if (!string.IsNullOrEmpty(item.Body)) return item.Body;
            try
            {
                var service = new NewsService(_http, CurrentCentralUrl, DebugLog);
                var body = await service.FetchBodyAsync(item);
                if (!string.IsNullOrEmpty(body)) item.Body = body;
                return body;
            }
            catch { return null; }
        }
    }
}
