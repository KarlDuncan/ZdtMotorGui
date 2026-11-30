using System;
using System.IO;
using System.Reflection;
using System.Windows;

namespace ZdtMotorWpf
{
    public partial class App : Application
    {
        static App()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbeddedAssembly;
        }

        /// <summary>单文件 exe：从自身资源里取 Zdt.X42S.dll，不依赖同目录的 dll。</summary>
        private static Assembly ResolveEmbeddedAssembly(object sender, ResolveEventArgs args)
        {
            if (!args.Name.StartsWith("Zdt.X42S", StringComparison.OrdinalIgnoreCase)) return null;

            using (Stream stream = typeof(App).Assembly.GetManifestResourceStream("Zdt.X42S.dll"))
            {
                if (stream == null) return null;

                byte[] data = new byte[stream.Length];
                int offset = 0;
                while (offset < data.Length)
                {
                    int read = stream.Read(data, offset, data.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }
                return Assembly.Load(data);
            }
        }
    }
}
