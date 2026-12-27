using System.Collections;
using System.Collections.ObjectModel;
using Prism.Ioc;
using WDE.Common.Utils;
using WDE.MVVM.Observable;

namespace WDE.MapRenderer.Managers
{
    public class ModuleManager : System.IDisposable
    {
        private readonly IContainerProvider containerProvider;
        private readonly IGameView gameView;

        // registration comes from the UI thread (IGameView.RegisterGameModule), draining happens
        // on the game thread in Update - hence the lock
        private readonly object pendingModulesLock = new();
        private HashSet<Func<IContainerProvider, IGameModule>> modulesToAdd = new();
        private HashSet<Func<IContainerProvider, IGameModule>> modulesToRemove = new();
        private List<(Func<IContainerProvider, IGameModule>, IGameModule, object?)> modules = new();
        // immutable snapshot for ForEach, which the UI thread calls too (context menu generation)
        private volatile IGameModule[] modulesSnapshot = [];
        public ObservableCollection<object> ViewModels { get; } = new();

        public ModuleManager(IContainerProvider containerProvider,
            IGameView gameView)
        {
            this.containerProvider = containerProvider;
            this.gameView = gameView;

            lock (pendingModulesLock)
            {
                foreach (var m in gameView.Modules)
                    modulesToAdd.Add(m);
            }

            gameView.ModuleRegistered += GameViewOnModuleRegistered;
            gameView.ModuleRemoved += GameViewOnModuleRemoved;
        }

        public void ForEach(Action<IGameModule> action)
        {
            foreach (var mod in modulesSnapshot)
                action(mod);
        }

        public async ValueTask ForEach(Func<IGameModule, ValueTask> action)
        {
            var snapshot = modulesSnapshot;
            for (var index = 0; index < snapshot.Length; index++)
            {
                await action(snapshot[index]);
            }
        }

        public void Update(float delta)
        {
            List<Func<IContainerProvider, IGameModule>>? toAdd = null;
            List<Func<IContainerProvider, IGameModule>>? toRemoveList = null;
            lock (pendingModulesLock)
            {
                if (modulesToAdd.Count > 0)
                {
                    toAdd = modulesToAdd.ToList();
                    modulesToAdd.Clear();
                }
                if (modulesToRemove.Count > 0)
                {
                    toRemoveList = modulesToRemove.ToList();
                    modulesToRemove.Clear();
                }
            }
            if (toAdd != null)
            {
                foreach (var m in toAdd)
                {
                    var moduleInstance = m(containerProvider);
                    moduleInstance.Initialize();
                    modules.Add((m, moduleInstance, moduleInstance.ViewModel));
                    if (moduleInstance.ViewModel != null)
                        ViewModels.Add(moduleInstance.ViewModel);
                }
            }
            if (toRemoveList != null)
            {
                foreach (var toRemove in toRemoveList)
                {
                    for (int i = 0; i < modules.Count; ++i)
                    {
                        if (modules[i].Item1 == toRemove)
                        {
                            modules[i].Item2.Dispose();
                            if (modules[i].Item3 != null)
                                ViewModels.Remove(modules[i].Item3);
                            modules.RemoveAt(i);
                            break;
                        }
                    }
                }
            }
            if (toAdd != null || toRemoveList != null)
                modulesSnapshot = modules.Select(x => x.Item2).ToArray();
            foreach (var module in modules)
            {
                try
                {
                    module.Item2.Update(delta);
                    if (failingModules.Count > 0)
                        failingModules.Remove(module.Item2);
                }
                catch (Exception e)
                {
                    // one module which can't cope with its data (a sniff which was not understood, a broken row)
                    // must not take the whole editor down with everything which is not saved in it: an exception
                    // which leaves the game loop ends the process
                    ReportFailure(failingModules, "Update", module.Item2, e);
                }
            }
        }

        // how many updates in a row have failed, per module which fails now
        private readonly Dictionary<IGameModule, int> failingModules = new();
        // the first failure is told with all it has, then one line from time to time: it can come in every frame
        private const int FailuresBetweenReports = 600;

        private readonly Dictionary<IGameModule, int> failingGuis = new();

        private static void ReportFailure(Dictionary<IGameModule, int> failing, string what, IGameModule module, Exception e)
        {
            failing.TryGetValue(module, out int failures);
            failing[module] = failures + 1;
            if (failures == 0)
                Console.WriteLine($"{what} of {module.GetType().Name} failed, the module goes on in the next frame:\n{e}");
            else if (failures % FailuresBetweenReports == 0)
                Console.WriteLine($"{what} of {module.GetType().Name} still fails ({failures} times in a row): {e.Message}");
        }

        private void GameViewOnModuleRemoved(Func<IContainerProvider, IGameModule> m)
        {
            lock (pendingModulesLock)
                modulesToRemove.Add(m);
        }

        private void GameViewOnModuleRegistered(Func<IContainerProvider, IGameModule> m)
        {
            lock (pendingModulesLock)
                modulesToAdd.Add(m);
        }

        public void Dispose()
        {
            gameView.ModuleRegistered -= GameViewOnModuleRegistered;
            gameView.ModuleRemoved -= GameViewOnModuleRemoved;
            foreach (var module in modules)
                module.Item2.Dispose();
            ViewModels.RemoveAll();
            modules.Clear();
            modulesSnapshot = [];
        }

        public void Render(float delta)
        {
            foreach (var module in modules)
                module.Item2.Render(delta);
        }

        public void RenderGUI()
        {
            foreach (var module in modules)
            {
                try
                {
                    module.Item2.RenderGUI();
                    if (failingGuis.Count > 0)
                        failingGuis.Remove(module.Item2);
                }
                catch (Exception e)
                {
                    // as in Update. The windows which the module left open are closed by the GUI itself when the
                    // frame ends (its error recovery, see ImGuiController).
                    ReportFailure(failingGuis, "GUI", module.Item2, e);
                }
            }
        }

        public void RenderTransparent()
        {
            foreach (var module in modules)
                module.Item2.RenderTransparent();
        }
    }
}