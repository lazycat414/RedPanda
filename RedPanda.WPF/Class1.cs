using LazyCat.Core;
using LazyCat.Core.Event;
using LazyCat.Net;
using RedPanda.ComfyUI;
using RedPanda.LLM;
using System.IO;
using System.Windows;

namespace RedPanda.WPF
{
    internal static class EShared
    {
        public static readonly EventBus EventBus = new();
    }

    public readonly struct ResEvent(BaseRes res) : IEvent
    {
        public readonly BaseRes cmd = res;
    }



    public static class ToolEx
    {
        static ChatWindow win;

        [EditorTool]
        public static void RedPanda()
        {
            if(win==null)
            {
                win = new ChatWindow();
                win.Owner = Application.Current.MainWindow;
                win.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
       
            win.Show();
        }

        [DIRegHook]
        public static void RegDI()
        {
            DI.Reg<IAIExpansion, ComfyImp>();

            DI.Reg<IChatConfigService, ChatConfigService>();

            var PluginDir = CEM.ToFilePath(CONS.PluginDir);

            var doc = Path.Combine(PluginDir, "RedPanda", "RedPanda.xml");

            Doc.Reg(doc);
        }    
    }

}
