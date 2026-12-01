using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;


namespace ClashManager.Core
{
    public sealed class AssemblyResolver
    {
        private static readonly Assembly assembly = Assembly.GetExecutingAssembly();
        private static int isInitialized;

        [ThreadStatic]
        private static HashSet<string> resolvingAssemblies;


        public static void Initialize()
        {
            if (Interlocked.Exchange(ref isInitialized, 1) == 0)
            {
                AppDomain.CurrentDomain.AssemblyResolve += AssemblyResolveEventHandler;
            }
        }


        private static Assembly AssemblyResolveEventHandler(object sender, ResolveEventArgs args)
        {
            if (string.IsNullOrEmpty(args?.Name))
            {
                return null;
            }

            AssemblyName requested = new AssemblyName(args.Name);
            string assemblyName = requested.Name;

            if (string.IsNullOrEmpty(assemblyName)
                || assemblyName.EndsWith(".resources", StringComparison.OrdinalIgnoreCase)
                || assemblyName.StartsWith("Autodesk.Navisworks.", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string directory = Path.GetDirectoryName(assembly.Location);
            if (string.IsNullOrEmpty(directory))
            {
                return null;
            }

            string assemblyPath = Path.Combine(directory, $"{assemblyName}.dll");
            if (!File.Exists(assemblyPath))
            {
                return null;
            }

            if (resolvingAssemblies == null)
            {
                resolvingAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            if (!resolvingAssemblies.Add(assemblyName))
            {
                return null;
            }

            try
            {
                Assembly loadedAssembly = FindLoadedAssembly(requested);
                if (loadedAssembly != null)
                {
                    return loadedAssembly;
                }

                Debug.WriteLine(assemblyPath);
                return Assembly.LoadFrom(assemblyPath);
            }
            finally
            {
                resolvingAssemblies.Remove(assemblyName);
            }
        }


        private static Assembly FindLoadedAssembly(AssemblyName requested)
        {
            byte[] requestedToken = requested.GetPublicKeyToken();
            bool checkToken = requestedToken != null && requestedToken.Length > 0;

            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (loaded.IsDynamic)
                {
                    continue;
                }

                AssemblyName candidate = loaded.GetName();
                if (!string.Equals(candidate.Name, requested.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (checkToken)
                {
                    byte[] candidateToken = candidate.GetPublicKeyToken();
                    if (candidateToken == null || !candidateToken.SequenceEqual(requestedToken))
                    {
                        continue;
                    }
                }

                if (requested.Version != null && candidate.Version != null && candidate.Version < requested.Version)
                {
                    continue;
                }

                return loaded;
            }

            return null;
        }
    }
}
