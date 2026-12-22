using System;
using WDE.Common.Disposables;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Prism.Commands;
using Prism.Events;
using PropertyChanged.SourceGenerator;
using WDE.Common;
using WDE.Common.CoreVersion;
using WDE.Common.Documents;
using WDE.Common.Events;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Services.Statistics;
using WDE.Common.Solution;
using WDE.Common.Tasks;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WoWDatabaseEditorCore.CoreVersion;
using WoWDatabaseEditorCore.Extensions;
using WoWDatabaseEditorCore.Services;
using WoWDatabaseEditorCore.Services.DotNetUtils;
using WoWDatabaseEditorCore.Services.Http;
using WoWDatabaseEditorCore.Services.NewItemService;
using WoWDatabaseEditorCore.Services.QuickLoadService;
using WoWDatabaseEditorCore.Services.Statistics;

namespace WoWDatabaseEditorCore.ViewModels
{
    public partial class QuickStartViewModel : ObservableBase, IDocument
    {
        private readonly ISolutionItemIconRegistry iconRegistry;
        private readonly ISolutionItemNameRegistry nameRegistry;
        private readonly IMostRecentlyUsedService mostRecentlyUsedService;
        private readonly IUserSettings userSettings;
        private readonly IDotNetService dotNetService;
        private bool showGiveStarBox;
        private bool showAvalonia12Box;
        public AboutViewModel AboutViewModel { get; }
        /// <summary>all the tiles, in the order of the quick load settings</summary>
        public List<QuickLoadTileViewModel> Tiles { get; } = new();
        /// <summary>the same tiles, split by the group of their editor</summary>
        public ObservableCollection<QuickLoadGroupViewModel> TileGroups { get; } = new();
        /// <summary>the editors the user opens most often from this page</summary>
        public ObservableCollection<QuickLoadTileViewModel> FeaturedTiles { get; } = new();
        private const int MaxFeaturedTiles = 4;
        private readonly Dictionary<string, int> openCounts;
        public ObservableCollection<MostRecentlyUsedViewModel> MostRecentlyUsedItems { get; } = new();
        public ObservableCollection<IWizardProvider> Wizards { get; } = new();
        public bool HasWizards { get; }

        /// <summary>filters the quick load tiles by name</summary>
        [Notify] private string searchText = "";
        [Notify] private bool isSearching;
        [Notify] private bool noSearchResults;
        [Notify] private bool hasRecentItems;
        [Notify] private bool showFeatured;

        public string? VersionText { get; }
        public ICommand OpenWhatsNewCommand { get; }
        public ICommand OpenQuickStartSettingsCommand { get; }
        public ICommand OpenFirstMatchCommand { get; }
        public ICommand ClearSearchCommand { get; }

        public ICommand DismissCommand { get; set; }
        public ICommand OpenGithubAndDismissCommand { get; set; }
        
        public bool ShowGiveStarBox
        {
            get => showGiveStarBox;
            set => SetProperty(ref showGiveStarBox, value);
        }

        public bool ShowAvalonia12Box
        {
            get => showAvalonia12Box;
            set
            {
                SetProperty(ref showAvalonia12Box, value);
                UpdateSettings();
            }
        }

        public ICommand DismissAvalonia12Command { get; }

        public string ProgramTitle { get; }
        
        public string ProgramSubtitle { get; }
        
        public object? QuickStartPanel { get; }

        [Notify] private bool isDotNet8Installed = true;

        public ICommand OpenDotNet8Website { get; }

        public QuickStartViewModel(ISolutionItemProvideService solutionItemProvideService, 
            IEnumerable<IWizardProvider> wizards,
            IEventAggregator eventAggregator,
            ISolutionItemIconRegistry iconRegistry,
            ISolutionItemNameRegistry nameRegistry,
            ICurrentCoreVersion currentCoreVersion,
            IMainThread mainThread,
            IMostRecentlyUsedService mostRecentlyUsedService,
            IDocumentManager documentManager,
            IParameterFactory parameterFactory,
            IUserSettings userSettings,
            IStatisticsService statisticsService,
            IApplicationReleaseConfiguration applicationReleaseConfiguration,
            IUrlOpenService urlOpenService,
            IDotNetService dotNetService,
            IWindowManager windowManager,
            IProgramNameService programNameService,
            IQuickLoadSettings quickLoadSettings,
            IMessageBoxService messageBoxService,
            AboutViewModel aboutViewModel,
            IWhatsNewService whatsNewService,
            Lazy<IConfigureService> configureService,
            IEnumerable<IQuickStartPanel> quickStartPanels)
        {
            this.iconRegistry = iconRegistry;
            this.nameRegistry = nameRegistry;
            this.mostRecentlyUsedService = mostRecentlyUsedService;
            this.userSettings = userSettings;
            this.dotNetService = dotNetService;
            ProgramTitle = programNameService.Title;
            ProgramSubtitle = programNameService.Subtitle;
            Wizards.AddRange(wizards.Where(w => w.IsCompatibleWithCore(currentCoreVersion.Current)));
            HasWizards = Wizards.Count > 0;
            AboutViewModel = aboutViewModel;
            QuickStartPanel = quickStartPanels.FirstOrDefault();
            if (aboutViewModel.VersionKnown)
                VersionText = $"build {aboutViewModel.BuildVersion} ({aboutViewModel.Branch})";

            OpenWhatsNewCommand = new DelegateCommand(whatsNewService.Open);
            OpenQuickStartSettingsCommand = new DelegateCommand(() => configureService.Value.ShowSettings<QuickLoadSettingsViewModel>());
            ClearSearchCommand = new DelegateCommand(() => SearchText = "");
            OpenFirstMatchCommand = new DelegateCommand(() =>
            {
                if (!isSearching)
                    return;
                foreach (var tile in Tiles)
                {
                    if (tile.IsVisible && tile.Info.IsEnabled)
                    {
                        LoadItemCommand!.Execute(tile.Info);
                        return;
                    }
                }
            });

            var all = solutionItemProvideService.All.ToList();
            quickLoadSettings.Sort(all);

            foreach (var item in all)
            {
                if (item.IsContainer || !item.ShowInQuickStart(currentCoreVersion.Current))
                    continue;

                if (!quickLoadSettings.IsVisible(item))
                    continue;
                
                bool enabled = true;

                if (!item.IsCompatibleWithCore(currentCoreVersion.Current))
                {
                    if (currentCoreVersion.IsSpecified)
                        continue;
                    else
                        enabled = false;
                }
                
                var info = new NewItemPrototypeInfo(item, enabled, quickLoadSettings.IsNewLineSeparator(item));

                if (info.RequiresName)
                    continue;
                
                var tile = new QuickLoadTileViewModel(info);
                Tiles.Add(tile);

                var group = TileGroups.FirstOrDefault(g => g.Name == info.GroupName);
                if (group == null)
                    TileGroups.Add(group = new QuickLoadGroupViewModel(info.GroupName, TileGroups.Count));
                group.Tiles.Add(tile);
            }

            openCounts = userSettings.Get<QuickStartUsage>().OpenCounts ?? new();
            ReloadFeaturedTiles();

            LoadItemCommand = new AsyncAutoCommand<NewItemPrototypeInfo>(async prototype =>
            {
                var item = await prototype.CreateSolutionItem("");
                if (item != null)
                {
                    eventAggregator.GetEvent<EventRequestOpenItem>().Publish(item);
                    openCounts[prototype.Name] = openCounts.GetValueOrDefault(prototype.Name) + 1;
                    userSettings.Update(new QuickStartUsage() { OpenCounts = openCounts });
                    ReloadFeaturedTiles();
                }
            }).WrapMessageBox<Exception, NewItemPrototypeInfo>(messageBoxService);

            OpenMostRecentlyUsedCommand = new AsyncAutoCommand<MostRecentlyUsedViewModel>(async item =>
            {
                eventAggregator.GetEvent<EventRequestOpenItem>().Publish(item.Item);
            });

            LoadWizard = new AsyncAutoCommand<IWizardProvider>(async item =>
            {
                var wizard = await item.Create();
                documentManager.OpenDocument(wizard);
            });

            DismissCommand = new DelegateCommand(() =>
            {
                ShowGiveStarBox = false;
                UpdateSettings();
            });

            OpenGithubAndDismissCommand = new DelegateCommand(() =>
            {
                urlOpenService.OpenUrl("https://github.com/BAndysc/WoWDatabaseEditor");
                DismissCommand.Execute(null);
            });

            parameterFactory.OnRegister().Safe().SubscribeAction(_ =>
            {
                ReloadMruList();
            });
            
            AutoDispose(eventAggregator.GetEvent<EventRequestOpenItem>().Subscribe(item =>
            {
                mainThread.Dispatch(ReloadMruList);
            }, true));

            void OnMruChanged() => mainThread.Dispatch(ReloadMruList);
            mostRecentlyUsedService.Changed += OnMruChanged;
            AutoDispose(new ActionDisposable(() => mostRecentlyUsedService.Changed -= OnMruChanged));

            ShowGiveStarBox = statisticsService.RunCounter > 20 &&
                              !applicationReleaseConfiguration.GetBool("SKIP_STAR_BOX").GetValueOrDefault() &&
                              !userSettings.Get<QuickStartSettings>().DismissedLeaveStarBox;

            showAvalonia12Box = !userSettings.Get<QuickStartSettings>().DismissedAvalonia12Box;

            DismissAvalonia12Command = new DelegateCommand(() => ShowAvalonia12Box = false);
            
            try
            {
                ReloadMruList();
            } catch (Exception)
            {
            }

            OpenDotNet8Website = new DelegateCommand(() =>
            {
                windowManager.OpenUrl(dotNetService.DownloadDotNet8Link.ToString());
            });

            async Task Initialize()
            {
                IsDotNet8Installed = await dotNetService.IsDotNet8Installed();
            }
            Initialize().ListenErrors();
        }

        private void UpdateSettings()
        {
            userSettings.Update(new QuickStartSettings()
            {
                DismissedLeaveStarBox = !ShowGiveStarBox,
                DismissedAvalonia12Box = !showAvalonia12Box
            });
        }

        private void OnSearchTextChanged()
        {
            var search = searchText.Trim();
            IsSearching = search.Length > 0;
            bool any = false;
            foreach (var tile in Tiles)
            {
                tile.IsVisible = search.Length == 0 || tile.Info.Name.Contains(search, StringComparison.OrdinalIgnoreCase);
                any |= tile.IsVisible;
            }
            foreach (var group in TileGroups)
                group.UpdateVisibility();
            NoSearchResults = !any;
            ShowFeatured = !IsSearching && FeaturedTiles.Count > 0;
        }

        private void ReloadFeaturedTiles()
        {
            FeaturedTiles.Clear();
            foreach (var tile in Tiles
                         .Where(t => t.Info.IsEnabled && openCounts.GetValueOrDefault(t.Info.Name) > 0)
                         .OrderByDescending(t => openCounts[t.Info.Name])
                         .Take(MaxFeaturedTiles))
                FeaturedTiles.Add(tile);
            ShowFeatured = !isSearching && FeaturedTiles.Count > 0;
        }

        private void ReloadMruList()
        {
            MostRecentlyUsedItems.Clear();
            foreach (var mru in mostRecentlyUsedService.MostRecentlyUsed)
            {
                var name = nameRegistry.GetName(mru);
                // most names already carry the id ("Item Recruit's Shirt (38) template") - don't repeat it
                if (!string.IsNullOrEmpty(mru.ExtraId) && !name.Contains($"({mru.ExtraId})"))
                    name += $" ({mru.ExtraId})";
                var vm = new MostRecentlyUsedViewModel(iconRegistry.GetIcon(mru), name, mru);
                MostRecentlyUsedItems.Add(vm);
            }
            HasRecentItems = MostRecentlyUsedItems.Count > 0;
        }

        public IAsyncCommand<NewItemPrototypeInfo> LoadItemCommand { get; }
        public AsyncAutoCommand<IWizardProvider> LoadWizard { get; }
        public AsyncAutoCommand<MostRecentlyUsedViewModel> OpenMostRecentlyUsedCommand { get; }
        
        public ImageUri? Icon => new ImageUri("Icons/wde_icon.png");
        public string Title => "Quick start";
        public ICommand Undo => AlwaysDisabledCommand.Command;
        public ICommand Redo => AlwaysDisabledCommand.Command;
        public ICommand Copy => AlwaysDisabledCommand.Command;
        public ICommand Cut => AlwaysDisabledCommand.Command;
        public ICommand Paste => AlwaysDisabledCommand.Command;
        public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
        public IAsyncCommand? CloseCommand { get; set; } = null;
        public bool CanClose => true;
        public bool IsModified => false;
        public IHistoryManager? History => null;
    }

    public struct QuickStartSettings : ISettings
    {
        public bool DismissedLeaveStarBox { get; set; }
        public bool DismissedAvalonia12Box { get; set; }
    }

    /// <summary>how many times each editor was opened from the quick start page, by its name</summary>
    public struct QuickStartUsage : ISettings
    {
        public Dictionary<string, int>? OpenCounts { get; set; }
    }

    public partial class QuickLoadGroupViewModel : ObservableBase
    {
        public string Name { get; }
        /// <summary>position of the group on the page, the view picks the accent color by it</summary>
        public int Index { get; }
        public List<QuickLoadTileViewModel> Tiles { get; } = new();
        /// <summary>false when no tile of the group matches the search text</summary>
        [Notify] private bool isVisible = true;

        public QuickLoadGroupViewModel(string name, int index)
        {
            Name = name;
            Index = index;
        }

        public void UpdateVisibility()
        {
            bool any = false;
            foreach (var tile in Tiles)
                any |= tile.IsVisible;
            IsVisible = any;
        }
    }

    public partial class QuickLoadTileViewModel : ObservableBase
    {
        public NewItemPrototypeInfo Info { get; }
        /// <summary>false when the tile doesn't match the search text</summary>
        [Notify] private bool isVisible = true;

        public QuickLoadTileViewModel(NewItemPrototypeInfo info)
        {
            Info = info;
        }
    }

    public class MostRecentlyUsedViewModel
    {
        public ImageUri Icon { get; }
        public string Name { get; }
        public ISolutionItem Item { get; }

        public MostRecentlyUsedViewModel(ImageUri icon, string name, ISolutionItem item)
        {
            Icon = icon;
            Name = name;
            Item = item;
        }
    }
}