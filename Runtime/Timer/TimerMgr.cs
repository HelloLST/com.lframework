using UnityEngine;
using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace LFramework
{
    /// <summary>
    /// 计时器数据
    /// </summary>
    public class TimerData
    {
        //持续时间
        private float duration;

        //是否循环
        private bool isLoop;

        //是否忽略时间缩放
        private bool ignoreTimeScale;

        //注册时的回调
        private Action onRegister;

        //更新时的回调(每帧)
        private Action<float> onUpdate;

        //完成时的回调
        private Action onComplete;

        //是否完成(到达目标时间)
        private bool isDone;

        //开始计时的时间(距游戏开始运行)
        private float beginTime;

        //上一次更新的时间(距游戏开始运行)
        private float lastUpdateTime;

        //暂停的总时长
        private float pauseTotalTime;

        //是否暂停
        private bool isPaused;

        //是否被销毁
        private bool isDisposed;

        //是否已在对象池中：防止同一实例被重复回池（重复入池会让两个持有者共享一个计时器）
        internal bool isPooled;

        //是否完成
        public bool IsCompleted
        {
            get
            {
                return isDone || isDisposed;
            }
        }

        /// <summary>
        /// 重置状态，准备复用（由 TimerMgr 池化时调用）
        /// </summary>
        internal void Reset()
        {
            duration = 0;
            isLoop = false;
            ignoreTimeScale = false;
            onRegister = null;
            onUpdate = null;
            onComplete = null;
            isDone = false;
            beginTime = 0;
            lastUpdateTime = 0;
            pauseTotalTime = 0;
            isPaused = false;
            isDisposed = false;
            isPooled = false;
        }

        /// <summary>
        /// 注册计时器
        /// </summary>
        public void Register(float duration, bool isLoop, bool ignoreTimeScale,
            Action onRegister, Action onComplete, Action<float> onUpdate)
        {
            this.duration = duration;
            this.isLoop = isLoop;
            this.ignoreTimeScale = ignoreTimeScale;
            this.onRegister = onRegister;
            this.onComplete = onComplete;
            this.onUpdate = onUpdate;

            onRegister?.Invoke();

            pauseTotalTime = 0;
            beginTime = GetWorldTime();
            lastUpdateTime = beginTime;
        }

        /// <summary>
        /// 暂停计时器
        /// </summary>
        public void Pause()
        {
            if (isPaused
                || IsCompleted)
            {
                return;
            }

            isPaused = true;
        }

        /// <summary>
        /// 恢复计时器
        /// </summary>
        public void Resume()
        {
            if (!isPaused
                || IsCompleted)
            {
                return;
            }

            isPaused = false;
        }

        /// <summary>
        /// 销毁计时器
        /// </summary>
        public void Dispose()
        {
            if (IsCompleted)
            {
                return;
            }

            isDisposed = true;
        }

        /// <summary>
        /// 更新计时器
        /// </summary>
        public void Update()
        {
            if (IsCompleted)
            {
                return;
            }

            if (isPaused)
            {
                pauseTotalTime += GetDeltaTime();
                lastUpdateTime = GetWorldTime();
                return;
            }

            onUpdate?.Invoke(GetTimeLeft());
            lastUpdateTime = GetWorldTime();
            if (GetWorldTime() >= GetTargetTime())
            {
                onComplete?.Invoke();

                if (isLoop)
                {
                    beginTime = GetWorldTime();
                    pauseTotalTime = 0;
                }
                else
                {
                    isDone = true;
                }
            }
        }

        /// <summary>
        /// 得到剩余时间
        /// </summary>
        public float GetTimeLeft()
        {
            if (IsCompleted
                || GetWorldTime() >= GetTargetTime())
            {
                return 0;
            }

            float timeLeft = GetTargetTime() - GetWorldTime();
            return timeLeft;
        }

        /// <summary>
        /// 得到剩余时间比例
        /// </summary>
        public float GetTimeLeftRatio()
        {
            if (IsCompleted
                || GetWorldTime() >= GetTargetTime())
            {
                return 1;
            }

            float timeLeftRatio = GetTimeLeft() / duration;
            return timeLeftRatio;
        }

        /// <summary>
        /// 得到时间(距游戏开始运行)
        /// </summary>
        private float GetWorldTime()
        {
            float worldTime = ignoreTimeScale
                ? Time.realtimeSinceStartup
                : Time.time;
            return worldTime;
        }

        /// <summary>
        /// 得到目标时间(距游戏开始运行)
        /// </summary>
        private float GetTargetTime()
        {
            float targetTime = beginTime + duration + pauseTotalTime;
            return targetTime;
        }

        /// <summary>
        /// 得到增量时间
        /// </summary>
        private float GetDeltaTime()
        {
            float deltaTime = GetWorldTime() - lastUpdateTime;
            return deltaTime;
        }
    }

    /// <summary>
    /// 计时器管理器
    /// </summary>
    public class TimerMgr : UnitySingleton<TimerMgr>, IModule, ITickable
    {
        //计时器列表
        private List<TimerData> m_TimerList = new List<TimerData>();

        //计时器列表(先缓存所有计时器)
        private List<TimerData> m_TimerListToAdd = new List<TimerData>();

        //空闲 TimerData 池，复用以避免 GC
        private Queue<TimerData> m_TimerPool = new Queue<TimerData>();

        //每帧更新的快照缓冲：容量稳态后不再分配；遍历它而不是实名表，回调里增删计时器才安全
        private readonly List<TimerData> m_UpdateBuffer = new List<TimerData>();

        private TimerData AcquireTimer()
        {
            if (m_TimerPool.Count > 0)
            {
                var t = m_TimerPool.Dequeue();
                t.Reset();
                return t;
            }
            return new TimerData();
        }

        /// <summary>
        /// 注册计时器
        /// </summary>
        public TimerData Register(float duration, bool isLoop = false, bool ignoreTimeScale = false
            , Action onRegister = null, Action onComplete = null, Action<float> onUpdate = null)
        {
            TimerData data = AcquireTimer();
            data.Register(duration, isLoop, ignoreTimeScale, onRegister, onComplete, onUpdate);
            m_TimerListToAdd.Add(data);
            return data;
        }

        /// <summary>
        /// 注册计时器
        /// </summary>
        public TimerData Register(float duration, Action onComplete = null)
        {
            TimerData data = AcquireTimer();
            data.Register(duration, false, false, null, onComplete, null);
            m_TimerListToAdd.Add(data);
            return data;
        }

        /// <summary>
        /// 注册常用计时器
        /// </summary>
        public TimerData Register(float duration, Action<float> onUpdate = null, Action onComplete = null, Action onRegister = null)
        {
            TimerData data = AcquireTimer();
            data.Register(duration, false, false, onRegister, onComplete, onUpdate);
            m_TimerListToAdd.Add(data);
            return data;
        }

        /// <summary>
        /// 销毁所有计时器
        ///
        /// 可在 onComplete 回调内调用（0.10.1 起）：回池走 <see cref="TryRecycle"/> 的幂等路径，
        /// 不会与随后那趟压缩重复入池。
        /// </summary>
        public void DisposeAll()
        {
            for (int i = 0; i < m_TimerList.Count; i++)
            {
                m_TimerList[i].Dispose();
                TryRecycle(m_TimerList[i]);
            }
            for (int i = 0; i < m_TimerListToAdd.Count; i++)
            {
                m_TimerListToAdd[i].Dispose();
                TryRecycle(m_TimerListToAdd[i]);
            }
            m_TimerList.Clear();
            m_TimerListToAdd.Clear();
        }

        /// <summary>
        /// 回收入池（幂等）：同一实例只入池一次。
        ///
        /// 非幂等会让两个持有者共享同一个 TimerData —— A 的循环计时器在 B 手里继续跑，
        /// 症状是"莫名多出来的回调"，且没有堆栈能指回注册方。
        /// </summary>
        private void TryRecycle(TimerData timer)
        {
            if (timer == null || timer.isPooled) return;

            timer.isPooled = true;
            m_TimerPool.Enqueue(timer);
        }

        /// <summary>
        /// 暂停所有计时器
        /// </summary>
        public void PauseAll()
        {
            foreach (var timer in m_TimerList)
            {
                timer.Pause();
            }
        }

        /// <summary>
        /// 恢复所有计时器
        /// </summary>
        public void ResumeAll()
        {
            foreach (var timer in m_TimerList)
            {
                timer.Resume();
            }
        }

        /// <summary>
        /// 更新所有计时器。
        ///
        /// 契约（0.10.1 起）：
        /// 1. **回调顺序 = 注册顺序** —— 同帧到期的多个计时器按注册先后触发 onUpdate / onComplete；
        /// 2. 本轮完成的计时器**不影响**其余计时器的相对顺序（下一帧仍是注册顺序）；
        /// 3. 回调里可以安全地 <c>Register</c> / <c>DisposeAll</c>（遍历的是快照，不是实名表）。
        ///
        /// 旧实现是"倒序遍历 + swap-remove"：回调顺序为注册逆序；完成一个就把表尾交换下来，
        /// 剩余顺序被打乱；且在 onComplete 里调用 DisposeAll 会因表已清空而越界，并把同一实例重复回池。
        /// </summary>
        public void UpdateAll()
        {
            if (m_TimerListToAdd.Count > 0)
            {
                for (int i = 0; i < m_TimerListToAdd.Count; i++)
                {
                    m_TimerList.Add(m_TimerListToAdd[i]);
                }
                m_TimerListToAdd.Clear();
            }

            if (m_TimerList.Count == 0) return;

            // ① 快照：回调里 Register 只进 ToAdd、DisposeAll 只清实名表，都不会动到本轮遍历
            m_UpdateBuffer.Clear();
            m_UpdateBuffer.AddRange(m_TimerList);

            // ② 正序触发 → 先注册先回调
            for (int i = 0; i < m_UpdateBuffer.Count; i++)
            {
                var timer = m_UpdateBuffer[i];
                // 已被本轮更早的回调（如 DisposeAll）回池：不要再动它
                if (timer.isPooled) continue;
                timer.Update();
            }
            m_UpdateBuffer.Clear();

            // ③ 一趟压缩：保持剩余元素的相对顺序，完成的统一回池（O(n)，无分配）
            int write = 0;
            for (int read = 0; read < m_TimerList.Count; read++)
            {
                var timer = m_TimerList[read];
                if (timer.IsCompleted)
                {
                    TryRecycle(timer);
                    continue;
                }
                m_TimerList[write++] = timer;
            }
            if (write < m_TimerList.Count)
            {
                m_TimerList.RemoveRange(write, m_TimerList.Count - write);
            }
        }

        /// <summary>
        /// 延迟指定秒数（UniTask 版本，作为协程替代）
        /// </summary>
        public static UniTask Delay(float seconds, bool ignoreTimeScale = false, CancellationToken cancellationToken = default)
        {
            return UniTask.Delay(
                TimeSpan.FromSeconds(seconds),
                ignoreTimeScale,
                PlayerLoopTiming.Update,
                cancellationToken);
        }

        #region ITickable 实现

        /// <summary>由 ModuleManager 统一驱动（Phase 5 / 5.1：不再自挂 Update，逐帧派发归一）。</summary>
        public void Tick(float deltaTime) => UpdateAll();

        #endregion

        #region IModule 实现

        public string DisplayName => GetType().Name;
        public UniTask InitializeAsync() => UniTask.CompletedTask;
        public void Dispose() => DisposeAll();

        #endregion
    }
}
