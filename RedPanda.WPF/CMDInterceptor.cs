using LazyCat.Core.Event;
using LazyCat.Core.Net;
using LazyCat.Net;
using System.Collections.Concurrent;

namespace RedPanda.WPF
{
    internal class CMDInterceptor : EditorClientCMDInterceptor
    {
        public static CMDInterceptor Instance { get; private set; }

        readonly ConcurrentDictionary<ulong, byte> bag = [];

        readonly ConcurrentQueue<(ulong id, DateTime time)> queue = [];

        public CMDInterceptor()
        {
            Instance = this;
        }

        public void RegRes(ulong id, int time_out)
        {
            if (id == 0) return;

            bag.TryAdd(id, 0);

            queue.Enqueue((id, DateTime.UtcNow.AddMilliseconds(time_out)));
        }

        public override void Handle(BaseCmd cmd)
        {
            if (cmd is BaseRes ev)
            {
                if (bag.TryRemove(ev.RPCID, out var _))
                {
                    EShared.EventBus.Publish(new ResEvent(ev));
                }

                while (queue.TryPeek(out var t))
                {
                    if (DateTime.UtcNow > t.time)
                    {
                        queue.TryDequeue(out var _);

                        if (bag.TryRemove(t.id, out var _))
                        {
                            EShared.EventBus.Publish(new ResEvent(new TimeoutRes { error = "time out", success = false }));
                        }
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else if(cmd is IEvent e)
            {
                EShared.EventBus.PublishSlow(e);
            }
        }
    }
}
