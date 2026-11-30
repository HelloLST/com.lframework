using System;
using System.Collections.Generic;

namespace LFramework.Architecture
{
    /// <summary>
    /// 事件通道的监听器集合（0.10.3 / 打磨台账 E2、E3）。
    ///
    /// 派发语义（三条都是刻意的，改动前先想清楚）：
    /// 1. **快照派发**：本轮新增的订阅不参与本轮（下一轮才生效）；
    /// 2. **退订立即生效**：回调里退订别人（或自己）后，本轮不会再回调到它 ——
    ///    退订通常发生在对象销毁的 OnDisable/OnDestroy，继续回调已销毁对象会抛
    ///    MissingReferenceException，那比"语义不一致"更难查；
    /// 3. **注册顺序派发**：先订阅先收到，顺序稳定可预测。
    ///
    /// 与 <c>EventCenter</c> 的差异是有意的：EventCenter 是纯快照（退订不影响本轮），
    /// 通道是"退订立即生效"。原因是两者承载的事件类型不同 —— 通道承载稳定的业务事件，
    /// 监听方多是场景里的 MonoBehaviour，生命周期随时可能被销毁。
    ///
    /// 旧实现是「倒序遍历 + <c>List.Remove</c> 立即删除」：退订自己恰好正确，
    /// 但退订别人会让后续元素整体前移，导致**同一个监听器被调用两次**或漏调。
    /// </summary>
    internal sealed class EventListenerCollection<TListener> where TListener : Delegate
    {
        private sealed class Entry
        {
            public TListener Callback;
            public bool Removed;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        /// <summary>派发快照缓冲：容量稳态后不再分配（事件派发可能每帧发生）。</summary>
        private readonly List<Entry> _raiseBuffer = new List<Entry>();

        /// <summary>派发深度：嵌套派发时不能复用上面那只缓冲，否则外层循环会被清掉。</summary>
        private int _raiseDepth;

        public int Count => _entries.Count;

        public void Add(TListener listener)
        {
            if (listener == null) return;

            // 去重保持旧语义（同一委托重复订阅只生效一次）
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (!entry.Removed && Equals(entry.Callback, listener)) return;
            }

            _entries.Add(new Entry { Callback = listener, Removed = false });
        }

        /// <summary>退订：立即从表里摘除并标记，使正在进行的派发也不会再回调到它。</summary>
        public void Remove(TListener listener)
        {
            if (listener == null) return;

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry.Removed || !Equals(entry.Callback, listener)) continue;

                entry.Removed = true;
                _entries.RemoveAt(i);
                return;
            }
        }

        /// <summary>
        /// 清空（SO 的 OnEnable / OnDisable 调用）。
        /// 先把条目标脏再清表：正在派发的快照引用着这些条目，标脏后它们会被跳过，
        /// 不会回调到已经"不在通道上"的对象。**不要**在这里清 _raiseBuffer，那会打断外层派发。
        /// </summary>
        public void Clear()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                _entries[i].Removed = true;
            }
            _entries.Clear();
        }

        /// <summary>
        /// 派发。<paramref name="invoke"/> 由调用方提供（非捕获静态 lambda，零分配），
        /// 是为了让无参通道与带参通道共用同一套遍历/隔离逻辑（E3）。
        /// </summary>
        public void Raise<TArg>(TArg arg, Action<TListener, TArg> invoke, string tag)
        {
            if (_entries.Count == 0) return;

            // 嵌套派发时另开一份缓冲：外层正在遍历复用的那只
            List<Entry> buffer = _raiseDepth == 0 ? _raiseBuffer : new List<Entry>(_entries.Count);
            buffer.Clear();
            buffer.AddRange(_entries);

            _raiseDepth++;
            try
            {
                for (int i = 0; i < buffer.Count; i++)
                {
                    Entry entry = buffer[i];
                    if (entry.Removed) continue;   // 本轮更早的回调里被退订

                    try
                    {
                        invoke(entry.Callback, arg);
                    }
                    catch (Exception e)
                    {
                        // 单个监听器炸掉不应该连累其余监听器，把异常就地拦下并定位到资产
                        LogManager.Error($"[EventChannel:{tag}] 监听器抛出异常：{e}", tag);
                    }
                }
            }
            finally
            {
                _raiseDepth--;
                if (_raiseDepth == 0) _raiseBuffer.Clear();
            }
        }
    }
}
