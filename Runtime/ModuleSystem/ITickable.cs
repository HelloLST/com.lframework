namespace LFramework
{
    /// <summary>
    /// 需要逐帧更新的模块实现此接口（Phase 5 / 5.1 自 IModule 拆分）。
    /// ModuleManager 只对 ITickable 调用 Tick——纯初始化型模块不再被迫写空方法，
    /// 派发循环也不必对空调用逐个 try-catch。
    ///
    /// <c>deltaTime</c> 由 <c>ModuleManager</c> 传 <c>Time.deltaTime</c>：
    /// **受 timeScale 影响**，暂停（<c>timeScale == 0</c>）时为 0。
    /// 用 dt 累加的模块在暂停期间不会推进（多数情况正是期望）；
    /// 暂停期间仍需推进的逻辑请自己改用 <c>Time.unscaledDeltaTime</c>（C4，0.11.0 起写明）。
    /// </summary>
    public interface ITickable
    {
        /// <summary>每帧回调，由 MonoManager.Update → ModuleManager 统一驱动，全工程唯一逐帧出口。</summary>
        void Tick(float deltaTime);
    }
}
