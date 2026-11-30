using System;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace LFramework
{
    /// <summary>
    /// 资源管理器 - 门面模式，持有 IResourceLoader 引用，委托实际加载逻辑
    /// </summary>
    public class ResourcesManager : SingletonBase<ResourcesManager>, IModule
    {
        private IResourceLoader _loader;

        // 最近一次经本门面设置的缓存参数：换后端时重放（0.10.2 / 台账 A2）。
        // 旧实现直接透传给 loader，换后端后新 loader 静默回到默认值（100 / 60s），
        // 业务以为自己设置过 —— 与 A2 同属"切换后端时行为不可预期"。
        private int? _configuredMaxCacheCount;
        private float? _configuredCleanupInterval;

        /// <summary>
        /// 加载器访问点：惰性创建，任何取用路径都拿得到可用实例。
        /// Phase 9：原实现只在 <see cref="Init"/> 里赋值，一旦有代码绕过 <c>Instance</c>
        /// 拿到未初始化的对象（例如反射构造的模块实例），这里就会是 null 并一路炸到 ReleaseAll。
        /// </summary>
        private IResourceLoader Loader
        {
            get
            {
                if (_loader == null) _loader = new ResourcesLoader();
                return _loader;
            }
        }

        protected override void Init()
        {
            base.Init();
            _loader = new ResourcesLoader();
            ApplyConfiguredSettings(_loader);
        }

        /// <summary>
        /// 替换资源加载器实现（如切换到 Addressables）。
        ///
        /// 契约（0.10.2 起，打磨台账 A2）：**切换等于销毁旧后端** ——
        /// 旧 loader 会先 <c>ReleaseAll</c>，若实现了 <see cref="IDisposable"/> 再一并 <c>Dispose</c>
        /// （停掉它的自动清理循环）。因此：
        /// - 只应在启动阶段调用，不要在业务运行中来回切；
        /// - 切换后旧后端加载的资源会被卸载，仍被业务持有的引用/句柄可能失效；
        /// - 经本门面设置过的缓存参数（上限 / 清理间隔）会重放到新 loader。
        /// </summary>
        public void SetLoader(IResourceLoader loader)
        {
            if (loader == null) throw new ArgumentNullException(nameof(loader));
            if (ReferenceEquals(loader, _loader)) return;

            IResourceLoader previous = _loader;
            if (previous != null)
            {
                LogManager.Warning(
                    $"[ResourcesManager] 切换资源后端：释放旧 loader（缓存 {previous.GetCacheCount()} 条）。" +
                    "旧后端加载的资源将被卸载 —— 仍在使用的引用/句柄可能失效，建议只在启动阶段切换。");
                DisposeLoader(previous);
            }

            _loader = loader;
            ApplyConfiguredSettings(loader);
        }

        /// <summary>
        /// 销毁一个 loader：先按接口契约归还全部资源，再（若支持）释放其内部生命周期。
        /// </summary>
        private static void DisposeLoader(IResourceLoader loader)
        {
            if (loader == null) return;

            try
            {
                loader.ReleaseAll();
            }
            catch (Exception e)
            {
                LogManager.Error($"[ResourcesManager] 释放旧 loader 缓存时抛异常（已忽略，继续销毁）: {e}");
            }

            if (loader is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception e)
                {
                    LogManager.Error($"[ResourcesManager] 销毁旧 loader 时抛异常（已忽略）: {e}");
                }
            }
        }

        /// <summary>把门面层记住的缓存参数重放到 loader（未设置过的项不动，保持后端默认）。</summary>
        private void ApplyConfiguredSettings(IResourceLoader loader)
        {
            if (loader == null) return;

            if (_configuredMaxCacheCount.HasValue) loader.SetMaxCacheCount(_configuredMaxCacheCount.Value);
            if (_configuredCleanupInterval.HasValue) loader.SetAutoCleanupInterval(_configuredCleanupInterval.Value);
        }

        public IResourceLoader GetLoader() => Loader;

        /// <summary>
        /// 只读地从缓存取资源，**不产生任何新的持有**（打磨台账 A4）。
        ///
        /// 用途：<see cref="IResourceHandle.Get{T}"/> —— 句柄已经持有资源，
        /// 再取一次只是"读出来用"，不应该变成又一份持有。
        /// 旧实现走 <c>Load</c>，在 A4 引入精确计数后会导致"每调一次 Get 就多一份
        /// 永不归还的隐式持有"，资源永不释放。
        ///
        /// 资源不在缓存时（已被容量淘汰）退回一次正常 Load，让句柄仍可用，
        /// 并记 Warning —— 句柄钉住的资源本不该被淘汰，出现即说明容量配置有问题。
        /// </summary>
        internal T Peek<T>(string path) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(path)) return null;

            if (Loader.TryPeek<T>(path, out T cached)) return cached;

            LogManager.Warning(
                $"[ResourcesManager] 句柄持有的资源已不在缓存中: {path}。" +
                "可能是容量上限过小，或句柄生命周期长于缓存条目；已重新加载一次。");
            return Loader.Load<T>(path);
        }

        #region 加载

        public T Load<T>(string path) where T : UnityEngine.Object
        {
            return Loader.Load<T>(path);
        }

        public T[] LoadAll<T>(string path) where T : UnityEngine.Object
        {
            return Loader.LoadAll<T>(path);
        }

        /// <summary>
        /// 归还 <see cref="LoadAll{T}"/> 在 <paramref name="folderPath"/> 下登记的所有资源，返回归还条数
        /// （打磨台账 A1）。
        ///
        /// LoadAll 现在会逐个登记进缓存并各计一次隐式持有，因此**必须归还**，
        /// 否则这批资源永远留在缓存里、容量策略也回收不掉。
        /// </summary>
        public int ReleaseAllFrom(string folderPath)
        {
            return Loader is ResourcesLoader concrete
                ? concrete.ReleaseAllFrom(folderPath)
                : 0;
        }

        /// <summary>
        /// 手动触发一次容量回收（A5），返回淘汰条数；自定义后端未实现时返回 0。
        /// 业务可在内存告警 / 切场景时主动调用，把缓存压回上限内。
        /// </summary>
        public int EvictToCapacity()
        {
            return Loader is ResourcesLoader concrete
                ? concrete.EvictToCapacity()
                : 0;
        }

        public void LoadAsync<T>(string path, Action<T> callback) where T : UnityEngine.Object
        {
            Loader.LoadAsync<T>(path, callback);
        }

        public UniTask<T> LoadAsync<T>(string path) where T : UnityEngine.Object
        {
            return Loader.LoadAsync<T>(path);
        }

        #endregion

        #region 释放

        public void Release(string path)
        {
            Loader.Release(path);
        }

        /// <summary>
        /// 【已废弃 · Phase 5 / 5.6】增加显式引用计数。
        /// 请改用 <see cref="Pin{T}"/> 返回的 <see cref="IResourceHandle"/>：
        /// 手工 AddRef/ReleaseRef 配对容易漏，句柄 Dispose 会自动归还，配对关系也可静态追踪。
        /// </summary>
        [Obsolete("请改用 ResourcesManager.Pin<T>() 返回的 IResourceHandle；手工 AddRef/ReleaseRef 配对易漏。旧 API 将在 1.x 后移除。")]
        public void AddRef(string path)
        {
            Loader.AddRef(path);
        }

        /// <summary>
        /// 【已废弃 · Phase 5 / 5.6】减少显式引用计数。
        /// 请改用 <see cref="Pin{T}"/> 返回的 <see cref="IResourceHandle"/>。
        /// </summary>
        [Obsolete("请改用 ResourcesManager.Pin<T>() 返回的 IResourceHandle；手工 AddRef/ReleaseRef 配对易漏。旧 API 将在 1.x 后移除。")]
        public void ReleaseRef(string path)
        {
            Loader.ReleaseRef(path);
        }

        /// <summary>
        /// 归还一次显式引用 —— <see cref="ResourceHandle.Dispose"/> 专用通道。
        /// 单独开这个方法是为了让句柄实现自身不触发上方两个 [Obsolete] 门面的弃用警告；
        /// 业务代码不要直接调用，请走 <see cref="Pin{T}"/> + Dispose。
        /// </summary>
        internal void ReleaseExplicitRef(string path)
        {
            Loader.ReleaseRef(path);
        }

        /// <summary>
        /// 以句柄方式钉住资源（Phase 5 / 5.6）：内部完成 Load + 显式引用 +1，
        /// 句柄 Dispose 时归还——比手工 AddRef/ReleaseRef 配对更难漏。
        /// 句柄释放后资源仍可能留在缓存（隐式持有），由容量/LRU 策略管理。
        /// </summary>
        public IResourceHandle Pin<T>(string path) where T : UnityEngine.Object
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path 为空", nameof(path));
            Loader.Load<T>(path);   // 确保已缓存（隐式持有 +1；已加载则为缓存命中）
            Loader.AddRef(path);    // 句柄显式钉住 +1
            return new ResourceHandle(this, path);
        }

        public void ReleaseUnused()
        {
            Loader.ReleaseUnused();
        }

        public void ReleaseAll()
        {
            Loader.ReleaseAll();
        }

        public void UnloadUnusedAssets(Action callback = null)
        {
            Loader.UnloadUnusedAssets(callback);
        }

        public void ForceUnload(Action callback = null)
        {
            Loader.UnloadUnusedAssets(() =>
            {
                GC.Collect();
                callback?.Invoke();
            });
        }

        #endregion

        #region 配置与诊断

        public void SetMaxCacheCount(int count)
        {
            _configuredMaxCacheCount = count;
            Loader.SetMaxCacheCount(count);
        }

        public void SetAutoCleanupInterval(float intervalSeconds)
        {
            _configuredCleanupInterval = intervalSeconds;
            Loader.SetAutoCleanupInterval(intervalSeconds);
        }

        public string GetCacheInfo()
        {
            return Loader.GetCacheInfo();
        }

        public int GetCacheCount()
        {
            return Loader.GetCacheCount();
        }

        public bool IsCached(string path)
        {
            return Loader.IsCached(path);
        }

        #endregion

        #region IModule 实现

        public string DisplayName => GetType().Name;
        public UniTask InitializeAsync() => UniTask.CompletedTask;

        /// <summary>
        /// 模块销毁：释放缓存并销毁 loader（停掉其自动清理循环），再把引用置空，
        /// 让后续取用惰性重建一个干净实例（0.10.2 / 台账 A2 —— 旧实现只 ReleaseAll，
        /// 循环与 CTS 会一直活到进程结束）。
        /// </summary>
        public void Dispose()
        {
            IResourceLoader loader = _loader;
            _loader = null;

            DisposeLoader(loader);
        }

        #endregion
    }
}
