using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;


namespace ClashManager.Core
{
    public sealed class AssemblyResolver
    {
        private static readonly Assembly assembly = Assembly.GetExecutingAssembly();


        public static void Initialize()
        {
            AppDomain.CurrentDomain.AssemblyResolve += AssemblyResolveEventHandler;
        }


        private static Assembly AssemblyResolveEventHandler(object sender, ResolveEventArgs args)
        {
            string assemblyName = new AssemblyName(args.Name).Name;

            if (string.IsNullOrEmpty(assemblyName))
            {
                throw new ArgumentNullException("AssemblyName");
            }

            string directory = Path.GetDirectoryName(assembly.Location);
            string assemblyPath = Path.Combine(directory, $"{assemblyName}.dll");

            if (File.Exists(assemblyPath))
            {
                Debug.WriteLine(assemblyPath);
                return Assembly.LoadFrom(assemblyPath);
            }

            return null;
        }


    }
}
