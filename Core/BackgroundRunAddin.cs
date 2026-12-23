using Autodesk.Navisworks.Api.Plugins;
using ClashManager.Helpers;
using ClashManager.Logging;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;


namespace ClashManager.Core
{
    // Started by TelegramBot.Worker: Roamer.exe -NoGui -ExecuteAddInPlugin ClashManager.BackgroundRunAddin.IBIM -Exit
    [Plugin("ClashManager.BackgroundRunAddin", "IBIM", DisplayName = "ClashManager background run")]
    [AddInPlugin(AddInLocation.None)]
    public class BackgroundRunAddin : AddInPlugin
    {
        private const string TaskFileVariable = "CLASHMANAGER_TASK_FILE";

        public override int Execute(params string[] parameters)
        {
            AssemblyResolver.Initialize();
            try
            {
                RunTask(Environment.GetEnvironmentVariable(TaskFileVariable));
                return 0;
            }
            catch (Exception ex)
            {
                // Without a result file the worker reports the failure itself.
                LogManager.Error(nameof(BackgroundRunAddin), $"Background run failed, see {TaskFileVariable}.", ex);
                return 1;
            }
            finally
            {
                LogManager.Shutdown();
            }
        }


        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunTask(string taskPath)
        {
            BackgroundTask task = BackgroundTask.Read(taskPath);
            Stopwatch stopwatch = Stopwatch.StartNew();
            BackgroundResult result;
            try
            {
                result = BackgroundClashRun.Run(task.FilePath, task.Options?.ModelNames);
            }
            catch (Exception ex)
            {
                LogManager.Error(nameof(BackgroundRunAddin), $"Clash run failed for '{task.FilePath}'.", ex);
                result = BackgroundResult.Failed(ex.Message, ex.ToString());
            }

            result.ExecutionTimeMilliseconds = stopwatch.ElapsedMilliseconds;
            result.Write(task.ResultFilePath);
        }
    }
}
