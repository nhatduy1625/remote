using System;
using System.Windows.Forms;

namespace RemoteClient
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            DpiUtil.EnableDpiAwareness(); // ✅ MUST be before any UI

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new ClientForm());
        }
    }
}
