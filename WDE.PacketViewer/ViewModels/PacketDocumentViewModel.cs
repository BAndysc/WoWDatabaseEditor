using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using AsyncAwaitBestPractices.MVVM;
using Avalonia.Threading;
using DynamicData.Binding;
using Microsoft.Extensions.Logging;
using Prism.Commands;
using Prism.Ioc;
using PropertyChanged.SourceGenerator;
using WDE.Common;
using WDE.Common.Collections;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Disposables;
using WDE.Common.History;
using WDE.Common.Managers;
using WDE.Common.Providers;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Types;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.MVVM;
using WDE.MVVM.Observable;
using WDE.PacketViewer.Filtering;
using WDE.PacketViewer.PacketParserIntegration;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.ProcessorProviders;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Processing.Processors.Utils;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.Settings;
using WDE.PacketViewer.Solutions;
using WDE.PacketViewer.Utils;
using WDE.SqlQueryGenerator;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;

namespace WDE.PacketViewer.ViewModels
{
    [AutoRegister]
    public partial class PacketDocumentViewModel : ObservableBase, ISolutionItemDocument, IProgress<float>
    {
        private readonly PacketDocumentSolutionItem solutionItem;
        private readonly IMainThread mainThread;
        private readonly IMessageBoxService messageBoxService;
        private readonly ICachedDatabaseProvider databaseProvider;
        private readonly IStatusBar statusBar;
        private readonly IPacketFilteringService filteringService;
        private readonly IDocumentManager documentManager;
        private readonly ITextDocumentService textDocumentService;
        private readonly IActionReactionProcessorCreator actionReactionProcessorCreator;
        private readonly IRelatedPacketsFinder relatedPacketsFinder;
        private readonly HistoryHandler filterHistory;
        private readonly ISniffLoader sniffLoader;
        private readonly IStreamSniffParser streamSniffParser;
        private readonly ISnifferProxy snifferProxy;
        private readonly PrettyFlagParameter prettyFlagParameter;
        private readonly PacketViewModelFactory packetViewModelCreator;

        public PacketDocumentViewModel(PacketDocumentSolutionItem solutionItem, 
            IMainThread mainThread,
            MostRecentlySearchedService mostRecentlySearchedService,
            ICachedDatabaseProvider databaseProvider,
            Func<INativeTextDocument> nativeTextDocumentCreator,
            IMessageBoxService messageBoxService,
            IPacketFilteringService filteringService,
            IDocumentManager documentManager,
            ITextDocumentService textDocumentService,
            IWindowManager windowManager,
            IPacketViewerSettings packetSettings,
            IEnumerable<IPacketDumperProvider> dumperProviders,
            IInputBoxService inputBoxService,
            IHistoryManager history,
            IPacketFilterDialogService filterDialogService,
            IActionReactionProcessorCreator actionReactionProcessorCreator,
            IRelatedPacketsFinder relatedPacketsFinder,
            ITeachingTipService teachingTipService,
            PacketDocumentSolutionNameProvider solutionNameProvider,
            ISniffLoader sniffLoader,
            IStreamSniffParser streamSniffParser,
            ISpellStore spellStore,
            IParsingSettings parsingSettings,
            ISnifferProxy snifferProxy,
            PrettyFlagParameter prettyFlagParameter,
            Func<IUpdateFieldsHistory> historyCreator,
            IStatusBar statusBar,
            IContainerProvider containerProvider)
        {
            this.statusBar = statusBar;
            this.memoryAllocator = AutoDispose(new RefCountedArena());
            this.solutionItem = solutionItem;
            this.mainThread = mainThread;
            this.messageBoxService = messageBoxService;
            this.filteringService = filteringService;
            this.documentManager = documentManager;
            this.textDocumentService = textDocumentService;
            this.actionReactionProcessorCreator = actionReactionProcessorCreator;
            this.relatedPacketsFinder = relatedPacketsFinder;
            this.sniffLoader = sniffLoader;
            this.streamSniffParser = streamSniffParser;
            this.snifferProxy = snifferProxy;
            this.prettyFlagParameter = prettyFlagParameter;
            ParsingSettings = parsingSettings;
            History = history;
            history.LimitStack(20);
            this.databaseProvider = databaseProvider;
            packetViewModelCreator = new PacketViewModelFactory(databaseProvider, spellStore);
            MostRecentlySearched = mostRecentlySearchedService.MostRecentlySearched;
            Title = solutionNameProvider.GetName(this.solutionItem);
            SolutionItem = solutionItem;
            FilterText = nativeTextDocumentCreator();
            SelectedPacketPreview = nativeTextDocumentCreator();
            SelectedPacketPreview.DisableUndo();
            packetStore = AutoDispose<IPacketViewModelStore>(solutionItem.File == null ? new NullPacketViewModelStore() : new PacketViewModelStore(solutionItem.File));
            Watch(this, t => t.FilteringProgress, nameof(ProgressUnknown));

            AutoDispose(history.AddHandler(new SelectedPacketHistory(this)));
            filterHistory = history.AddHandler(new HistoryHandler());
            
            //filteredPackets = visiblePackets = AllPackets;
            ApplyFilterCommand = new AsyncCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                if (inApplyFilterCommand)
                    return;

                inApplyFilterCommand = true;
                mostRecentlySearchedItem = FilterText.ToString();
                RaisePropertyChanged(nameof(MostRecentlySearchedItem));
                inApplyFilterCommand = false;

                if (!string.IsNullOrEmpty(FilterText.ToString()))
                {
                    mostRecentlySearchedService.Add(FilterText.ToString());
                }

                if (currentActionToken != filteringToken)
                    throw new Exception("Invalid concurrent access!");
                filteringToken?.Cancel();
                filteringToken = null;
                currentActionToken = null;
                await (currentFiltering = FilterPackets(FilterText.ToString()));
            });

            SaveToFileCommand = new AsyncCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                var path = await windowManager.ShowSaveFileDialog("Text file|txt");
                if (path == null)
                    return;

                LoadingInProgress = true;
                FilteringInProgress = true;
                try
                {
                    await using StreamWriter writer = File.CreateText(path);
                    int i = 0;
                    int count = FilteredPackets.Count;
                    foreach (var packet in FilteredPackets)
                    {
                        await writer.WriteLineAsync(await packetStore.GetTextAsync(packet));
                        if ((i % 10000) == 0)
                            Report(i * 1.0f / count);
                    }
                }
                catch (Exception e)
                {
                    LOG.LogError(e, "Error during saving file");
                    await this.messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                        .SetTitle("Fatal error")
                        .SetMainInstruction("Fatal error during saving file")
                        .SetContent(e.Message)
                        .WithOkButton(false)
                        .Build());
                }
                LoadingInProgress = false;
                FilteringInProgress = false;
            });
            
            OpenSuggestionsCommand = new DelegateCommand(() =>
                documentManager.OpenDocument(containerProvider.Resolve<SniffSuggestionsDocumentViewModel>((typeof(PacketDocumentViewModel), this))));

            OpenHelpCommand = new DelegateCommand(() => windowManager.OpenUrl("https://github.com/BAndysc/WoWDatabaseEditor/wiki/Packet-Viewer"));
            
            On(() => SelectedPacket, doc =>
            {
                ShownOffset = null;
                if (doc != null)
                    SelectedPacketPreview.FromString(packetStore.GetText(doc));
            });

            On(() => SplitUpdate, _ =>
            {
                SplitPacketsIfNeededAsync().Wait();
                // the same packet in the other list (the rows are still the old ones, it can't be selected yet)
                if (selectedPacket != null)
                    selectAfterFiltering = InCurrentPackets(selectedPacket);
                ((ICommand)ApplyFilterCommand).Execute(null);
            });
            
            On(() => HidePlayerMove, _ =>
            {
                ((ICommand)ApplyFilterCommand).Execute(null);
            });
            
            On(() => DisableFilters, _ =>
            {
                ((ICommand)ApplyFilterCommand).Execute(null);
            });
            
            foreach (var dumper in dumperProviders)
                Processors.Add(new(dumper));

            ShowInReplayCommand = new AsyncAutoCommand<PacketViewModel?>(vm => vm == null ? Task.CompletedTask : ShowInReplay(vm), vm => vm != null && CanShowInReplay);

            QuickRunProcessor = new AsyncAutoCommand<ProcessorViewModel>(async (processor) =>
            {
                using var _ = memoryAllocator.Increment();

                LoadingInProgress = true;
                FilteringInProgress = true;
                try
                {
                    var tokenSource = new CancellationTokenSource();
                    AssertNoOnGoingTask();
                    currentActionToken = tokenSource;

                    await RunProcessorsAndOpenResults(new List<ProcessorViewModel>() { processor }, tokenSource.Token);
                }
                catch (Exception e)
                {
                    LOG.LogError(e, "Error during quick run processor");
                    await ShowProcessingError(e);
                }
                LoadingInProgress = false;
                FilteringInProgress = false;
                currentActionToken = null;
            });
            
            RunProcessors = new AsyncAutoCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                var processors = Processors.Where(s => s.IsChecked).ToList();
                if (processors.Count == 0)
                    return;

                LoadingInProgress = true;
                FilteringInProgress = true;
                try
                {
                    var tokenSource = new CancellationTokenSource();
                    AssertNoOnGoingTask();
                    currentActionToken = tokenSource;

                    await RunProcessorsAndOpenResults(processors, tokenSource.Token).ConfigureAwait(true);
                }
                catch (Exception e)
                {
                    LOG.LogError(e, "Error during run processors");
                    await ShowProcessingError(e);
                }
                LoadingInProgress = false;
                FilteringInProgress = false;
                currentActionToken = null;

            }, () => Processors.Any(c => c.IsChecked));
            
            foreach (var proc in Processors)
                AutoDispose(proc.ToObservable(p => p.IsChecked)
                    .SubscribeAction(_ => RunProcessors.RaiseCanExecuteChanged()));

            UndoCommand = new DelegateCommand(history.Undo, () => history.CanUndo);
            RedoCommand = new DelegateCommand(history.Redo, () => history.CanRedo);
            History.PropertyChanged += (_, _) =>
            {
                UndoCommand.RaiseCanExecuteChanged();
                RedoCommand.RaiseCanExecuteChanged();
            };

            async Task Find(string searchText, int start, int direction)
            {
                if (FilteringInProgress || SearchingInProgress)
                {
                    await messageBoxService.SimpleDialog("Error", "Filtering/Searching in progress", "Can't find while filtering is in progress");
                    return;
                }
                using var _ = memoryAllocator.Increment();

                async Task<int> FindPacketIndex()
                {
                    FastByteSearcher.OpenedFileSearcher fileSearcher = default;
                    try
                    {
                        var searcher = new FastByteSearcher(searchText, true, false);
                        fileSearcher = packetStore.OpenFileSearcher(searcher);
                        var count = VisiblePackets.Count;
                        var enumerator = new EnumeratorUtils.FindEnumerator(start, count, direction, true);
                        int checkedCount = 0;
                        int prevPct = 0;
                        while (enumerator.Next(out var i))
                        {
                            if (packetStore.PacketContainsText(ref fileSearcher, VisiblePackets[i]))
                                return i;

                            checkedCount++;
                            var pct = (int)(checkedCount * 100.0f / count);
                            if (pct != prevPct)
                            {
                                prevPct = pct;
                                mainThread.Dispatch(() => FilteringProgress = pct);
                            }
                        }
                    }
                    finally
                    {
                        fileSearcher.Dispose();
                    }

                    return -1;
                }

                int index;
                try
                {
                    FilteringInProgress = true;
                    SearchingInProgress = true;
                    FilteringInProgress = true;
                    FilteringProgress = 0;
                    index = await Task.Run(FindPacketIndex);
                    FilteringProgress = 1;
                }
                finally
                {
                    FilteringInProgress = false;
                    FilteringInProgress = false;
                    SearchingInProgress = false;
                }

                if (index != -1)
                    SelectedPacket = VisiblePackets[index];
                else
                {
                    await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                        .SetTitle("Find")
                        .SetMainInstruction("Not found")
                        .SetContent("Cannot find text: " + searchText)
                        .WithOkButton(true)
                        .Build());
                }
            }

            ToggleFindCommand = new DelegateCommand(() => FindPanelEnabled = !FindPanelEnabled);
            CloseFindCommand = new DelegateCommand(() => FindPanelEnabled = false);
            FindPreviousCommand = new AsyncAutoCommand<string>(async searchText =>
            {
                var start = SelectedPacket != null ? VisiblePackets.IndexOf(SelectedPacket) : 0;
                await Find(searchText, start, -1);
            }, str => str is { } s && !string.IsNullOrEmpty(s));
            FindNextCommand = new AsyncAutoCommand<string>(async searchText =>
            {
                var start = SelectedPacket != null ? VisiblePackets.IndexOf(SelectedPacket) : 0;
                await Find(searchText, start, 1);
            }, str => str is { } s && !string.IsNullOrEmpty(s));

            FindRelatedPacketsCommands = new AsyncAutoCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                if (selectedPacket == null)
                    return;

                // (another number after the split, and the filter can hide it)
                var toFind = selectedPacket;
                if (!await EnsureSplitOrDismiss())
                    return;
                toFind = selectedPacket ?? InCurrentPackets(toFind) ?? toFind;

                FilteringInProgress = true;
                FilteringProgress = -1;
                var tokenSource = new CancellationTokenSource();
                AssertNoOnGoingTask();
                currentActionToken = tokenSource;
                IFilterData? newFilterData = await GetRelatedFilters(toFind.Packet.BaseData.Number, tokenSource.Token);
                FilteringInProgress = false;
                currentActionToken = null;

                if (newFilterData == null)
                    return;

                var previous = FilterData;
                if (!FilterData.IsEmpty)
                {
                    if (!await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                        .SetTitle("Find related packets")
                        .SetMainInstruction("Your current filter data is not empty")
                        .SetContent("Do you want to override current filter data?")
                        .WithButton("Override", true)
                        .WithButton("Merge", false)
                        .Build()))
                    {
                        // (into a copy: undo gives the old one back)
                        var merged = new FilterData(previous);
                        merged.SetMinMax(Min(previous.MinPacketNumber, newFilterData.MinPacketNumber),
                            Max(previous.MaxPacketNumber, newFilterData.MaxPacketNumber));
                        if (newFilterData.IncludedGuids != null)
                            foreach (var guid in newFilterData.IncludedGuids)
                                merged.IncludeGuid(guid);
                        if (newFilterData.ForceIncludePacketNumbers != null)
                            foreach (var packet in newFilterData.ForceIncludePacketNumbers)
                                merged.IncludePacketNumber(packet);
                        newFilterData = merged;
                    }
                }

                // (the text which was typed to find the packet would hide the rest of the scene)
                await ShowOnly(newFilterData, FindRelatedName);
            });

            ExcludeEntryCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null || vm.Entry == 0)
                    return;
                
                await ChangeFilter(FilterChange.HideEntry, [vm.MainActor ?? new UniversalGuid { Entry = vm.Entry }]);
            }, vm => vm is { } pvm && pvm.Entry != 0);

            IncludeEntryCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null || vm.Entry == 0)
                    return;
                
                await ChangeFilter(FilterChange.AddEntry, [vm.MainActor ?? new UniversalGuid { Entry = vm.Entry }]);
            }, vm => vm is { } pvm && pvm.Entry != 0);
            
            ExcludeGuidCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null || vm.MainActor == null)
                    return;
                
                await ChangeFilter(FilterChange.HideThis, [vm.MainActor.Value]);
            }, vm => vm is { } pvm && pvm.MainActor != null);
            
            IncludeGuidCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null || vm.MainActor == null)
                    return;
                
                await ChangeFilter(FilterChange.AddThis, [vm.MainActor.Value]);
            }, vm => vm is { } pvm && pvm.MainActor != null);
            
            ExcludeOpcodeCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null)
                    return;
                
                FilterData.ExcludeOpcode(vm.Opcode);
                await ApplyFilterCommand.ExecuteAsync();
            },  vm => vm != null);
            
            IncludeOpcodeCommand = new AsyncAutoCommand<PacketViewModel?>(async vm =>
            {
                using var _ = memoryAllocator.Increment();

                if (vm == null)
                    return;
                
                FilterData.IncludeOpcode(vm.Opcode);
                await ApplyFilterCommand.ExecuteAsync();
            }, vm => vm != null);
            
            AutoDispose(this.ToObservable(o => o.SelectedPacket).SubscribeAction(_ =>
            {
                ExcludeEntryCommand.RaiseCanExecuteChanged();
                IncludeEntryCommand.RaiseCanExecuteChanged();
                ExcludeGuidCommand.RaiseCanExecuteChanged();
                IncludeGuidCommand.RaiseCanExecuteChanged();
                ExcludeOpcodeCommand.RaiseCanExecuteChanged();
                IncludeOpcodeCommand.RaiseCanExecuteChanged();
                ShowInReplayCommand.RaiseCanExecuteChanged();
            }));

            ExplainSelectedPacketCommand = new AsyncAutoCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                if (!reasonPanelVisibility || actionReactionProcessor == null)
                    return;
                if (selectedPacket == null)
                    return;
                
                DetectedActions.Clear();
                var detected = actionReactionProcessor.GetAllActions(selectedPacket.Id);
                if (detected != null)
                    DetectedActions.AddRange(detected.Select(s => new DetectedActionViewModel(s)));
                
                DetectedEvents.Clear();
                var events = actionReactionProcessor.GetAllEvents(selectedPacket.Id);
                if (events != null)
                    DetectedEvents.AddRange(events.Select(s => new DetectedEventViewModel(s)));
                
                var reasons = actionReactionProcessor.GetPossibleEventsForAction(selectedPacket.Packet.BaseData);
                Predictions.Clear();
                foreach (var reason in reasons)
                {
                    Predictions.Add(new ActionReasonPredictionViewModel(selectedPacket.Packet.BaseData, reason.rate.Value, reason.rate.Explain, reason.@event));
                }
                PossibleActions.Clear();
                var actions = actionReactionProcessor.GetPossibleActionsForEvent(selectedPacket.Packet.BaseData.Number);
                foreach (var action in actions)
                {
                    var actionHappened = actionReactionProcessor.GetAction(action.packetId);
                    if (actionHappened == null)
                        continue;
                    PossibleActions.Add(new PossibleActionViewModel(selectedPacket.Packet.BaseData, action.chance, "", actionHappened.Value));
                }
            }, () => ReasonPanelVisibility);

            On(() => ReasonPanelVisibility, isVisible =>
            {
                if (!isVisible)
                    return;
                ApplyFilterCommand.ExecuteAsync().ContinueWith(_ =>
                {
                    ExplainSelectedPacketCommand.Execute(null);
                }, TaskContinuationOptions.NotOnCanceled | TaskContinuationOptions.NotOnFaulted).ListenErrors();
            });

            AutoDispose(this.ToObservable(o => o.SelectedPacket)
                .CombineLatest(this.ToObservable(o => o.ReasonPanelVisibility))
                .SubscribeAction(
                _ =>
                {
                    ExplainSelectedPacketCommand.Execute(null);
                }));
            
            OpenFilterDialogCommand = new AsyncAutoCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                var newData = await filterDialogService.OpenFilterDialog(FilterData);
                if (newData != null)
                {
                    FilterData = newData;
                    await ApplyFilterCommand.ExecuteAsync();
                }
            });

            JumpToPacketCommand = new DelegateCommand<int?>(packetId =>
            {
                if (!packetId.HasValue)
                    return;
                var packet = filteredPackets.FirstOrDefault(p => p.Id == packetId.Value);
                if (packet != null)
                    SelectedPacket = packet;
            });
            
            GoToPacketCommand = new AsyncAutoCommand(async () =>
            {
                using var _ = memoryAllocator.Increment();

                var min = filteredPackets[0].Id;
                var max = filteredPackets[^1].Id;
                var jumpTo = await inputBoxService.GetUInt("Go to packet number", $"Specify the packet id to jump to ({min}-{max})");
                if (!jumpTo.HasValue)
                    return;

                SelectPacket(jumpTo.Value);
            }, () => filteredPackets.Count > 0);

            AutoDispose(this.ToObservable(o => o.FilteredPackets)
                .SubscribeAction(_ => GoToPacketCommand.RaiseCanExecuteChanged()));
            
            wrapLines = packetSettings.Settings.WrapLines;
            splitUpdate = packetSettings.Settings.AlwaysSplitUpdates;
            hidePlayerMove = packetSettings.Settings.AlwaysHidePlayerMovePackets;
            if (!string.IsNullOrEmpty(packetSettings.Settings.DefaultFilter))
                FilterText.FromString(packetSettings.Settings.DefaultFilter);

            On(() => SplitUpdate, @is =>
            {
                if (!@is)
                    return;
                if (teachingTipService.ShowTip("PACKETS_SPLIT_UPDATE"))
                    ShowSplitUpdateTip = true;
            });

            UpdateHistoryViewModel = AutoDispose(new UpdateHistoryViewModel(historyCreator,  prettyFlagParameter, JumpToPacketCommand, this.ToObservable(p => p.SelectedPacket)));

            if (solutionItem.File != null)
            {
                Loading = LoadSniff();
                Loading.ListenErrors();
            }
            else
            {
                Listen();
            }

            AutoDispose(new ActionDisposable(() => currentActionToken?.Cancel()));
            AutoDispose(new ActionDisposable(() => liveStreamToken?.Cancel()));
            AutoDispose(() =>
            {
                AllPackets.Clear();
                AllPacketsSplit?.Clear();
                FilteredPackets.Clear();
                VisiblePackets.Clear();
                HeapCompaction.RequestSoon();
            });
        }

        public bool CanShowInReplay => Processors.Any(p => p.IsReplay);

        /// <summary>Goes to the time of a packet in the sniff replay, which is made when it isn't open.</summary>
        /// <param name="packetNumber">the packet</param>
        /// <param name="actor">whom to select, null = whom the packet is about</param>
        public Task ShowInReplay(int packetNumber, UniversalGuid? actor = null) =>
            CurrentPackets.FirstOrDefault(p => p.Id == packetNumber) is { } packet ? ShowInReplay(packet, actor) : Task.CompletedTask;

        private async Task ShowInReplay(PacketViewModel packet, UniversalGuid? chosenActor = null)
        {
            // read before the replay is made: that can load the packets again
            var time = packet.Time;
            var actor = chosenActor ?? packet.MainActor;
            if (OpenReplay == null && Processors.FirstOrDefault(p => p.IsReplay) is { } replayProcessor)
                await QuickRunProcessor.ExecuteAsync(replayProcessor);
            OpenReplay?.ShowMoment(time, actor);
        }

        /// <summary>Selects a packet, or the last one before it when the filter hides it.</summary>
        public void SelectPacketOrPrevious(long packetNumber)
        {
            PacketViewModel? best = null;
            foreach (var packet in filteredPackets)
            {
                if (packet.Id <= packetNumber && (best == null || packet.Id > best.Id))
                    best = packet;
            }

            if (best != null)
                SelectedPacket = best;
        }

        /// <summary>The text of the selected packet scrolls to the object: there can be many in one packet.</summary>
        public void ShowInSelectedPacket(UniversalGuid guid)
        {
            ShownOffset = null;
            if (selectedPacket != null)
                ShownOffset = PacketTexts.FindObject(packetStore.GetText(selectedPacket), guid.ToHexString());
        }

        /// <returns>false when the filter hides it</returns>
        public bool SelectPacket(long packetNumber)
        {
            using var _ = memoryAllocator.Increment();

            int? jumpToId = null;
            for (var index = 0; index < filteredPackets.Count; index++)
            {
                if (filteredPackets[index].Id == packetNumber)
                {
                    jumpToId = index;
                    break;
                }
            }

            if (jumpToId.HasValue)
                SelectedPacket = filteredPackets[jumpToId.Value];
            return jumpToId.HasValue;
        }

        private CancellationTokenSource? liveStreamToken;

        private unsafe void Listen()
        {
            liveStreamToken = new CancellationTokenSource();
            streamSniffParser.OnPacketArrived += packets =>
            {
                using var _ = memoryAllocator.Increment(); // better safe than sorry

                var splitter = new SplitUpdateProcessor(new GuidExtractorProcessor(), AllPacketsSplit?.Count ?? 0, memoryAllocator);
                sniffGameBuild = packets.GameVersion;
                ClientMajorVersion = packets.ClientMajorVersion;
                prettyFlagParameter.InitializeBuild(sniffGameBuild);
                splitter.Initialize(sniffGameBuild);
                if (splitUpdate)
                    AllPacketsSplit ??= new();
                using (AllPackets.SuspendNotifications())
                {
                    foreach (ref var packet in packets.Packets_.AsSpan())
                    {
                        PacketViewModel packetViewModel;
                        fixed (PacketHolder* ptr = &packet) // safe, because the Packets array is allocated with Marshal.AllocHGlobal
                            packetViewModel = packetViewModelCreator.Process(ptr, packet.BaseData.Number)!;

                        packetViewModel.Diff = AllPackets.Count == 0 ? 0 : (int)packet.BaseData.Time.ToDateTime().Subtract(AllPackets[^1].Time).TotalMilliseconds;
                        AllPackets.Add(packetViewModel);

                        if (splitUpdate)
                        {
                            IEnumerable<(Pointer<PacketHolder>, int)>? splitted;
                            fixed (PacketHolder* ptr = &packet)
                                splitted = splitter.Process(ptr);
                            if (splitted == null)
                            {
                                AllPacketsSplit!.Add(packetViewModel);
                                if (filteringService.IsMatched(packetViewModel, packetStore, DisableFilters ? "" : FilterText.ToString(), DisableFilters ? null : FilterData))
                                    FilteredPackets.Add(packetViewModel);
                            }
                            else
                            {
                                foreach (var split in splitted)
                                {
                                    var splitPacketViewModel = packetViewModelCreator.Process(split.Item1, split.Item2)!;
                                    splitPacketViewModel.Diff = AllPacketsSplit!.Count == 0 ? 0 : (int)split.Item1.Value.BaseData.Time.ToDateTime().Subtract(AllPacketsSplit[^1].Time).TotalMilliseconds;
                                    AllPacketsSplit!.Add(splitPacketViewModel);
                                    if (filteringService.IsMatched(splitPacketViewModel, packetStore, DisableFilters ? "" : FilterText.ToString(), DisableFilters ? null : FilterData))
                                        FilteredPackets.Add(splitPacketViewModel);
                                }
                            }
                        }
                        else
                        {
                            if (filteringService.IsMatched(packetViewModel, packetStore, DisableFilters ? "" : FilterText.ToString(), DisableFilters ? null : FilterData))
                                FilteredPackets.Add(packetViewModel);
                        }
                    }
                }

                if (splitUpdate)
                {
                    var finalized = splitter.FinalizePackets();
                    if (finalized != null)
                    {
                        foreach (var split in finalized)
                        {
                            var splitPacketViewModel = packetViewModelCreator.Process(split.Item1, split.Item2)!;
                            splitPacketViewModel.Diff = AllPacketsSplit!.Count == 0 ? 0 : (int)split.Item1.Value.BaseData.Time.ToDateTime().Subtract(AllPacketsSplit[^1].Time).TotalMilliseconds;
                            AllPacketsSplit!.Add(splitPacketViewModel);
                            if (filteringService.IsMatched(splitPacketViewModel, packetStore, DisableFilters ? "" : FilterText.ToString(), DisableFilters ? null : FilterData))
                                FilteredPackets.Add(splitPacketViewModel);
                        }
                    }
                }

            };
            streamSniffParser.Start(memoryAllocator, liveStreamToken.Token);
            snifferProxy.Listen(liveStreamToken.Token);
            snifferProxy.OnSnifferPacketArrived += raw =>
            {
                streamSniffParser.Send(raw);
            };
        }

        /// <summary>The packet, or its first part, after the splitting was turned on or off.</summary>
        private PacketViewModel? InCurrentPackets(PacketViewModel packet) =>
            CurrentPackets.FirstOrDefault(p => p.OriginalId == packet.OriginalId);

        private Task? currentFiltering;
        private PacketViewModel? selectAfterFiltering;

        private async Task<bool> EnsureSplitOrDismiss()
        {
            using var _ = memoryAllocator.Increment();

            if (!splitUpdate)
            {
                if (!await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Packet processor")
                    .SetMainInstruction("Please enable Split UPDATE_OBJECT")
                    .SetContent(
                        "In order to make this package processor work, you must enable the UPDATE_OBJECT splitting")
                    .WithButton("Enable split UPDATE_OBJECT", true)
                    .WithCancelButton(false)
                    .Build()))
                    return false;
                splitUpdate = true;
                await SplitPacketsIfNeededAsync();
                RaisePropertyChanged(nameof(SplitUpdate));
                // it filters the packets again, nothing else can run meanwhile
                while (currentFiltering is { IsCompleted: false } filtering)
                    await filtering;
            }

            return true;
        }

        private int? Min(int? a, int? b) => a.HasValue ? (b.HasValue ? Math.Min(a.Value, b.Value) : a) : b;
        private int? Max(int? a, int? b) => a.HasValue ? (b.HasValue ? Math.Max(a.Value, b.Value) : a) : b;

        private unsafe Task SplitPacketsIfNeededAsync()
        {
            using var _ = memoryAllocator.Increment();

            if (!splitUpdate)
                return Task.CompletedTask;
            
            if (AllPacketsSplit != null) 
                return Task.CompletedTask;

            return Task.Run(() =>
            {
                using var _ = memoryAllocator.Increment();

                var packets = new FastObservableCollection<PacketViewModel>();
                var splitter = new SplitUpdateProcessor(new GuidExtractorProcessor(), 0, memoryAllocator);
                splitter.Initialize(sniffGameBuild);
                foreach (var packet in AllPackets)
                {
                    var splitted = splitter.Process(packet.PacketPtr);
                    if (splitted == null)
                        packets.Add(packet);
                    else
                    {
                        foreach (var split in splitted)
                        {
                            packets.Add(packetViewModelCreator.Process(split.Item1, split.Item2)!);
                        }
                    }
                }

                var finalized = splitter.FinalizePackets();
                if (finalized != null)
                    foreach (var split in finalized)
                    {
                        packets.Add(packetViewModelCreator.Process(split.Item1, split.Item2)!);
                    }

                // (only when it is complete: others look at it meanwhile)
                AllPacketsSplit = packets;
                UpdateHistoryViewModel.Invalidate(AllPacketsSplit);
            });
        }

        private async Task ShowProcessingError(Exception e)
    {
        var notSupported = e as TableNotSupportedException ?? (e as AggregateException)?.Flatten().InnerExceptions.OfType<TableNotSupportedException>().FirstOrDefault();
        if (notSupported != null)
        {
            // an expected limit of the core (e.g. CMaNGOS has no creature_text), not a bug to report
            await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                .SetIcon(MessageBoxIcon.Warning)
                .SetTitle("Not supported")
                .SetMainInstruction("This dump isn't available for the current core")
                .SetContent($"The current database has no `{notSupported.TableName.Table}` table.")
                .WithOkButton(true)
                .Build());
            return;
        }

        await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
            .SetIcon(MessageBoxIcon.Error)
            .SetTitle("Fatal error")
            .SetMainInstruction("Fatal error during processing")
            .SetContent(
                "Sorry, fatal error occured, this is probably a bug in processors, please report it in github\n\n" + e)
            .WithOkButton(true)
            .Build());
    }

    private async Task RunProcessorsAndOpenResults(IReadOnlyList<ProcessorViewModel> processors, CancellationToken token)
        {
            using var _ = memoryAllocator.Increment();

            string? textOutput;
            try
            {
                textOutput = await RunProcessorsThreaded(processors, token);
            }
            catch (AggregateException e)
            {
                LOG.LogError(e.InnerExceptions[0], "Error during running processors");
                throw e.InnerExceptions[0];
            }
            catch (Exception e)
            {
                LOG.LogError(e, "Error during running processors");
                throw;
            }

            if (token.IsCancellationRequested)
                return;

            List<IDocument>? documents;
            try
            {
                documents = await RunDocumentProcessorsThreaded(processors, token);
            }
            catch (Exception e)
            {
                LOG.LogError(e, "Error during running processors");
                throw;
            }
            
            if (token.IsCancellationRequested)
                return;

            if (textOutput != null && !string.IsNullOrEmpty(textOutput))
            {
                var name = processors.FirstOrDefault(p => p.IsTextDumper)?.Name;
                var extension = processors.Where(p => p.IsTextDumper)
                    .Select(p => p.Extension).Distinct().Count() == 1
                    ? processors.First(p => p.IsTextDumper).Extension
                    : "txt";
                documentManager.OpenDocument(textDocumentService.CreateDocument( $"{name} ({Title})", textOutput,  extension!, true));
            }

            if (documents != null)
                OpenDumperResults(documents);
        }

        /// <summary>Shows documents produced by document dumpers, like the UI's 'run processors' does: the sniff
        /// replay (a background result) in the 3D view, the others as tabs. Also used by the MCP packet_dump tool.</summary>
        public void OpenDumperResults(IEnumerable<IDocument> documents)
        {
            foreach (var doc in documents)
            {
                // the sniff replay used to open a blank tab only to keep it alive: shown in the 3D view instead,
                // closed there or with this sniff
                if (doc is IBackgroundDumperResult background)
                {
                    // held only while open: a closed replay (and its whole SniffReplay) must not stay alive
                    // until this sniff is closed
                    if (!backgroundResultsCleanupRegistered)
                    {
                        backgroundResultsCleanupRegistered = true;
                        AutoDispose(() =>
                        {
                            foreach (var result in backgroundResults.ToList())
                                result.Dispose();
                            backgroundResults.Clear();
                        });
                    }
                    // one replay of a sniff at a time: two of them would be drawn over each other
                    if (background is ISniffReplayResult)
                        OpenReplay?.Dispose();
                    backgroundResults.Add(background);
                    background.Disposed += () => backgroundResults.Remove(background);
                    background.Show();
                }
                else
                    documentManager.OpenDocument(doc);
            }
        }

        private readonly List<IBackgroundDumperResult> backgroundResults = new();
        private ISniffReplayResult? OpenReplay => backgroundResults.OfType<ISniffReplayResult>().LastOrDefault();
        private bool backgroundResultsCleanupRegistered;

        public async Task<string?> RunProcessorsThreaded(IReadOnlyList<ProcessorViewModel> processors, CancellationToken cancellationToken)
        {
            using var _ = memoryAllocator.Increment();

            // the dumpers ask only the cache for names and texts
            await databaseProvider.WaitForCache();

            List<(ProcessorViewModel viewModel, IPacketTextDumper dumper)> textDumpers = new();
            foreach (var processor in processors)
            {
                if (processor.IsTextDumper)
                   textDumpers.Add((processor, await processor.CreateTextProcessor(ParsingSettings)));
            }

            if (textDumpers.Any(d => d.dumper.RequiresSplitUpdateObject))
                if (!await EnsureSplitOrDismiss())
                    return null;

            return await Task.Run(() =>
            {
                StringBuilder output = new();
                float totalProgress = textDumpers.Count;
                float processed = 0;
                foreach (var pair in textDumpers)
                {
                    var task = RunProcessor(cancellationToken, pair.dumper, new Progress<float>(i =>
                    {
                        Report((processed + i) / totalProgress);
                    }));
                    task.Wait(cancellationToken);
                    processed += 1;

                    Report(-1);

                    pair.dumper.Process().Wait(cancellationToken);
                    
                    var dumperTask = pair.dumper.Generate();
                    dumperTask.Wait(cancellationToken);
                    
                    if (processors.Count > 1)
                        output.AppendLine(" -- " + pair.viewModel.Name);
                    output.Append(dumperTask.Result);

                    if (processors.Count > 1)
                        output.AppendLine("\n\n");
                }

                return output.ToString();
            }, cancellationToken).ConfigureAwait(true);
        }

        public async Task<List<IDocument>?> RunDocumentProcessorsThreaded(IReadOnlyList<ProcessorViewModel> processors, CancellationToken cancellationToken)
        {
            using var _ = memoryAllocator.Increment();

            List<IDocument> documents = new();
            List<(ProcessorViewModel viewModel, IPacketDocumentDumper dumper)> documentsDumpers = new();
            foreach (var processor in processors)
            {
                if (processor.IsDocumentDumper)
                    documentsDumpers.Add((processor, await processor.CreateDocumentProcessor(ParsingSettings)));
            }

            if (documentsDumpers.Any(d => d.dumper.RequiresSplitUpdateObject))
                if (!await EnsureSplitOrDismiss())
                    return null;

            await Task.Run(() =>
            {
                float totalProgress = documentsDumpers.Count;
                float processed = 0;
                foreach (var pair in documentsDumpers)
                {
                    var task = RunProcessor(cancellationToken, pair.dumper, new Progress<float>(i =>
                    {
                        Report((processed + i) / totalProgress);
                    }));
                    task.Wait(cancellationToken);
                    processed += 1;

                    if (cancellationToken.IsCancellationRequested)
                        return;
                    
                    Report(-1);

                    pair.dumper.Process().Wait(cancellationToken);
                }
            }, cancellationToken).ConfigureAwait(true);
            
            if (cancellationToken.IsCancellationRequested)
                return null;

            foreach (var pair in documentsDumpers)
            {
                documents.Add(await pair.dumper.Generate(this));
            }

            if (cancellationToken.IsCancellationRequested)
                return null;
            
            return documents;
        }

        /// <summary>Runs a processor over EVERY packet of the sniff (the filter doesn't apply; split UPDATE_OBJECT when
        /// it's on), both steps for a two-step processor. For tools that index the whole sniff (MCP sniff_* tools).</summary>
        public Task RunOverAllPackets(IPacketProcessor<bool> processor, CancellationToken cancellationToken)
        {
            var all = CurrentPackets.ToList();
            var build = sniffGameBuild;
            return Task.Run(async () =>
            {
                if (processor is ITwoStepPacketBoolProcessor twoStep)
                {
                    foreach (var packet in all)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        twoStep.PreProcess(ref packet.Packet);
                    }
                    await twoStep.PostProcessFirstStep();
                }
                processor.Initialize(build);
                foreach (var packet in all)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    processor.Process(ref packet.Packet);
                }
            }, cancellationToken);
        }

        private async Task RunProcessor(CancellationToken cancellationToken, IPacketProcessor<bool> dumper, IProgress<float> progress)
        {
            using var _ = memoryAllocator.Increment();

            var packetsCount = (long)FilteredPackets.Count;
            long processed = 0;
            // ReSharper disable once SuspiciousTypeConversion.Global
            if (dumper is ITwoStepPacketBoolProcessor preprocessor)
            {
                packetsCount *= 2;
                foreach (var packet in FilteredPackets)
                {
                    processed++;
                    preprocessor.PreProcess(ref packet.Packet);
                    if ((processed % 10000) == 0)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            break;
                        progress.Report(processed * 1.0f / packetsCount);
                    }
                }

                await preprocessor.PostProcessFirstStep();
            }

            // ReSharper disable once SuspiciousTypeConversion.Global
            if (dumper is IUnfilteredTwoStepPacketBoolProcessor unfilteredPreprocessor)
            {
                var all = splitUpdate ? AllPacketsSplit! : AllPackets;
                packetsCount += all.Count;
                for (var index = 0; index < all.Count; index++)
                {
                    var packet = all[index];
                    processed++;
                    if (!unfilteredPreprocessor.UnfilteredPreProcess(ref packet.Packet))
                    {
                        processed += all.Count - index;
                        break;
                    }

                    if ((processed % 10000) == 0)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            break;
                        Report(processed * 1.0f / packetsCount);
                    }
                }
            }

            if (dumper is IUnfilteredPacketProcessor unfilteredPacketProcessor)
            {
                int j = 0;
                var all = splitUpdate ? AllPacketsSplit! : AllPackets;
                
                dumper.Initialize(sniffGameBuild);
                for (var index = 0; index < FilteredPackets.Count; index++)
                {
                    var packet = FilteredPackets[index];

                    while (j < all.Count && all[j].Id < packet.Id)
                    {
                        unfilteredPacketProcessor.ProcessUnfiltered(ref all[j++].Packet);
                    }

                    processed++;
                    j++;
                    dumper.Process(ref packet.Packet);
                    if ((processed % 10000) == 0)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            break;
                        Report(processed * 1.0f / packetsCount);
                    }
                }
                while (j < all.Count && !cancellationToken.IsCancellationRequested && unfilteredPacketProcessor.WantsAfterTheLast(in all[j].Packet))
                    unfilteredPacketProcessor.ProcessUnfiltered(ref all[j++].Packet);
            }
            else
            {
                dumper.Initialize(sniffGameBuild);
                foreach (var packet in FilteredPackets)
                {
                    processed++;
                    dumper.Process(ref packet.Packet);
                    if ((processed % 10000) == 0)
                    {
                        if (cancellationToken.IsCancellationRequested)
                            break;
                        Report(processed * 1.0f / packetsCount);
                    }
                }
            }
        }

        public void Report(float value)
        {
            mainThread.Dispatch(() => FilteringProgress = value * 100f);
        }
        
        /// <summary>Why the sniff couldn't be loaded, null when it could (or is still being loaded)</summary>
        public string? LoadError { get; private set; }

        /// <summary>Ends when the packets of the file are there, or when they can't be loaded.</summary>
        public Task Loading { get; } = Task.CompletedTask;

        private async Task LoadSniff()
        {
            using var _ = memoryAllocator.Increment();
            using var fullSpeed = FullSpeed.Begin("Loading a sniff");

            LoadingInProgress = true;
            FilteringInProgress = true;

            AssertNoOnGoingTask();
            currentActionToken = new CancellationTokenSource();
            
            try
            {
                var packets = await sniffLoader.LoadSniff(memoryAllocator, solutionItem.File!, solutionItem.CustomVersion, currentActionToken.Token, true, this);
                
                // a warning, not a modal box: awaiting the box held the whole load until someone clicked it (a sniff
                // opened through MCP stayed at 0 packets)
                if (!packetStore.Load((DumpFormatType)packets.DumpType))
                    statusBar.PublishNotification(new PlainNotification(NotificationType.Warning,
                        "Failed to load the _parsed.txt output file of the sniff. Without this file, text output will be missing in the packets."));

                if (currentActionToken.IsCancellationRequested)
                {
                    LoadingInProgress = false;
                    currentActionToken = null;
                    return;
                }
                
                sniffGameBuild = packets.GameVersion;
                ClientMajorVersion = packets.ClientMajorVersion;
                prettyFlagParameter.InitializeBuild(sniffGameBuild);
                using (AllPackets.SuspendNotifications())
                {
                    for (var index = 0; index < packets.Packets_.Count; index++)
                    {
                        unsafe
                        {
                            AllPackets.Add(packetViewModelCreator.Process(packets.Packets_.GetPointer(index), packets.Packets_[index].BaseData.Number)!);
                        }
                    }
                }
            }
            catch (ParserException e)
            {
                // nothing is being loaded any more: who waits for the sniff (e.g. an MCP client) must not wait
                // for somebody to close the box
                LoadError = e.Message;
                LoadingInProgress = false;
                FilteringInProgress = false;
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetIcon(MessageBoxIcon.Error)
                    .SetTitle("Error with parser")
                    .SetMainInstruction("Parser error")
                    .SetContent(e.Message)
                    .WithOkButton(false)
                    .Build());
                if (CloseCommand != null)
                    await CloseCommand.ExecuteAsync();
            }
            catch (Exception e)
            {
                LOG.LogError(e, "Error during loading sniff");
            }

            FilteringProgress = -1;
            await SplitPacketsIfNeededAsync().ConfigureAwait(true);
            LoadingInProgress = false;
            FilteringInProgress = false;
            currentActionToken = null;
            await ApplyFilterCommand.ExecuteAsync();
        }

        private void AssertNoOnGoingTask()
        {
            if (currentActionToken != null)
            {
                LOG.LogError("Invalid concurrent task access!");
                throw new Exception("Invalid concurrent task access!");
            }
        }
        
        private const string FindRelatedName = "Find related packets";
        private const string ChangeFilterName = "Change the filter";

        /// <summary>Leaves only what the filter lets through, whatever was typed. Can be undone.</summary>
        public Task ShowOnly(IFilterData filterData, string actionName) => SetFilter(filterData, "", actionName);

        private Task SetFilter(IFilterData filterData, string text, string actionName)
        {
            var (previous, previousText) = (FilterData, FilterText.ToString());
            FilterData = filterData;
            FilterText.FromString(text);
            filterHistory.PushAction(new AnonymousHistoryAction(actionName, () => RestoreFilter(previous, previousText), () => RestoreFilter(filterData, text)));
            return ApplyFilterCommand.ExecuteAsync();
        }

        /// <summary>False while something else runs (the sniff is loaded, a dump is made...)</summary>
        public bool CanChangeFilter => currentActionToken == filteringToken && !LoadingInProgress;

        /// <summary>Shows only some objects of the sniff, or hides them. What was typed stays, unless only they are wanted. Can be undone.</summary>
        public Task ChangeFilter(FilterChange change, IReadOnlyCollection<UniversalGuid> objects)
        {
            if (!CanChangeFilter)
                return Task.CompletedTask;
            var text = change is FilterChange.OnlyThis or FilterChange.OnlyEntry ? "" : FilterText.ToString();
            var known = CurrentPackets.Where(p => p.MainActor.HasValue).Select(p => p.MainActor!.Value);
            return SetFilter(FilterData.With(change, objects, known), text, ChangeFilterName);
        }

        /// <summary>Finds what belongs to what an object does at a time, as "Find related packets" does for the selected packet.</summary>
        public Task FindRelatedTo(UniversalGuid guid, DateTime time)
        {
            if (!CanChangeFilter)
                return Task.CompletedTask;
            PacketViewModel? found = null;
            foreach (var packet in CurrentPackets)
            {
                if (packet.MainActor is not { } actor || !actor.Equals(guid))
                    continue;
                if (found != null && packet.Time > time)
                    break;
                found = packet; // the last one until the time, or the first one there is
            }
            if (found == null)
                return Task.CompletedTask;
            SelectedPacket = found;
            return FindRelatedPacketsCommands.ExecuteAsync();
        }

        /// <summary>Plays what the filter lets through now, in place of the replay which is open. It goes on at the time where it was.</summary>
        public async Task ReplayAgain(DateTime time)
        {
            if (!CanChangeFilter || Processors.FirstOrDefault(p => p.IsReplay) is not { } replayProcessor)
                return;
            var old = OpenReplay;
            await QuickRunProcessor.ExecuteAsync(replayProcessor);
            if (OpenReplay is { } replay && replay != old)
                replay.ShowMoment(time, null);
        }

        /// <summary>"Find related packets" without any question: the filter which is there is replaced.</summary>
        /// <exception cref="RelatedPacketsFinder.NoRelatedActionsException">Nothing belongs to the packet, the message tells why.</exception>
        public async Task ShowRelatedPackets(int packetNumber, CancellationToken token)
        {
            var all = splitUpdate ? AllPacketsSplit! : AllPackets;
            var filterData = await Task.Run(() => relatedPacketsFinder.Find(sniffGameBuild, filteredPackets, all, packetNumber, token), token);
            await ShowOnly(filterData, FindRelatedName);
        }

        private async Task<IFilterData?> GetRelatedFilters(int start, CancellationToken token)
        {
            using var _ = memoryAllocator.Increment();

            try
            {
                var all = splitUpdate ? AllPacketsSplit! : AllPackets;
                return await Task.Run(() =>
                    relatedPacketsFinder.Find(sniffGameBuild, filteredPackets, all, start, token), token);
            }
            catch (TaskCanceledException)
            {
                return null;
            }
            catch (RelatedPacketsFinder.NoRelatedActionsException e)
            {
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Find related packets")
                    .SetMainInstruction("Nothing related to this packet was found")
                    .SetContent(e.Message + "\n\nThe filter was not changed.")
                    .WithOkButton(true)
                    .Build());
            }
            catch (Exception e)
            {
                // (the command would stay "in progress" forever)
                LOG.LogError(e, "Error while finding related packets");
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Find related packets")
                    .SetMainInstruction("Finding related packets failed")
                    .SetContent(e.Message)
                    .WithOkButton(true)
                    .Build());
            }

            return null;
        }

        private void RestoreFilter(IFilterData filterData, string text)
        {
            // (something else runs, e.g. a dump: it would be cancelled)
            if (currentActionToken != filteringToken)
                return;
            FilterData = filterData;
            FilterText.FromString(text);
            ((ICommand)ApplyFilterCommand).Execute(null);
        }
        
        private async Task FilterPackets(string filter)
        {
            using var _ = memoryAllocator.Increment();

            FilteringInProgress = true;
            var tokenSource = new CancellationTokenSource();
            filteringToken = tokenSource;    
            AssertNoOnGoingTask();
            currentActionToken = tokenSource;

            try
            {
                var previouslySelected = selectAfterFiltering ?? selectedPacket;
                selectAfterFiltering = null;
                var result = await filteringService.Filter(splitUpdate && AllPacketsSplit != null ? AllPacketsSplit : AllPackets, packetStore, DisableFilters ? "" : filter, DisableFilters ? null : FilterData, tokenSource.Token, this);
                if (result != null)
                {
                    using (FilteredPackets.SuspendNotifications())
                    using (VisiblePackets.SuspendNotifications())
                    {
                        FilteredPackets.Clear();
                        FilteredPackets.AddRange(result);
                        VisiblePackets.Clear();
                        if (hidePlayerMove)
                            VisiblePackets.AddRange(result.Where(r => !IsPlayerMovePacket(r)));
                        else
                            VisiblePackets.AddRange(result);
                    }
                    // (the view takes the selection away when the rows are changed)
                    SelectedPacket = previouslySelected;
                    if (VisiblePackets.Count > 0)
                    {
                        DateTime prevTime = VisiblePackets[0].Time;
                        foreach (var packet in VisiblePackets)
                        {
                            packet.Diff = (int)packet.Time.Subtract(prevTime).TotalMilliseconds;
                            prevTime = packet.Time;
                        }
                    }

                    if (ReasonPanelVisibility)
                    {
                        actionReactionProcessor = actionReactionProcessorCreator.Create();
                        actionReactionProcessor.Initialize(sniffGameBuild);
                        foreach (var f in filteredPackets)
                            actionReactionProcessor.PreProcess(ref f.Packet);
                        foreach (var f in filteredPackets)
                            actionReactionProcessor.Process(ref f.Packet);
                    }
                    else
                        actionReactionProcessor = null;
                }
            }
            catch (Exception e)
            {
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Filtering error")
                    .SetMainInstruction("Filtering error")
                    .SetContent(e.Message)
                    .WithOkButton(true)
                    .Build());
            }

            if (filteringToken == tokenSource)
            {
                currentActionToken = null;
                filteringToken = null;
                FilteringInProgress = false;
            }
        }

        private bool IsPlayerMovePacket(PacketViewModel packetViewModel)
        {
            return (packetViewModel.Opcode.StartsWith("CMSG_MOVE_") && !packetViewModel.Opcode.StartsWith("CMSG_MOVE_DISMISS_VEHICLE")) ||
                   packetViewModel.Opcode.StartsWith("SMSG_MOVE_");
        }

        #region Properties

        public IParsingSettings ParsingSettings { get; }
        
        private string? mostRecentlySearchedItem;
        public string? MostRecentlySearchedItem
        {
            get => mostRecentlySearchedItem;
            set
            {
                if (mostRecentlySearchedItem == value)
                    return;

                if (value != null && !MostRecentlySearched.Contains(value))
                    value = null;
                
                SetProperty(ref mostRecentlySearchedItem, value);
                if (value != null)
                {
                    FilterText.FromString(value);
                    // without this there was an exception in Avalonia 11 when changing the most recently searched
                    // from the list
                    Dispatcher.UIThread.Post(() => ApplyFilterCommand.ExecuteAsync());
                }
            }
        }

        private ActionReactionProcessor? actionReactionProcessor;

        private IPacketViewModelStore packetStore;
        
        [Notify] FastObservableCollection<PacketViewModel> filteredPackets = new();
        [Notify] FastObservableCollection<PacketViewModel> visiblePackets = new();
        [Notify] PacketViewModel? selectedPacket;
        /// <summary>Where the text of the selected packet tells what the user wants to see, null = nowhere.</summary>
        [Notify] private int? shownOffset;
        [Notify] float filteringProgress;
        [Notify] private bool filteringInProgress;
        [Notify] private bool loadingInProgress;
        [Notify] private bool searchingInProgress;
        [Notify] private bool splitUpdate;
        [Notify] private bool hidePlayerMove;
        [Notify] private bool disableFilters;
        [Notify] private bool findPanelEnabled;
        [Notify] private bool wrapLines;
        [Notify] private bool reasonPanelVisibility;
        [Notify] private bool showSplitUpdateTip;

        public bool ProgressUnknown => filteringProgress < 0;
        #endregion

        private bool inApplyFilterCommand;
        private CancellationTokenSource? filteringToken;
        private CancellationTokenSource? currentActionToken;
        public AsyncAutoCommand RunProcessors { get; }
        public AsyncAutoCommand<ProcessorViewModel> QuickRunProcessor { get; }
        public ObservableCollection<ProcessorViewModel> Processors { get; } = new();
        private RefCountedArena memoryAllocator;
        private FastObservableCollection<PacketViewModel> AllPackets { get; } = new ();
        private FastObservableCollection<PacketViewModel>? AllPacketsSplit { get; set; }
        private FastObservableCollection<PacketViewModel> CurrentPackets => IsSplit ? AllPacketsSplit! : AllPackets;

        /// <summary>The updates of many objects are packets of their own: all the packets have other numbers then.</summary>
        public bool IsSplit => splitUpdate && AllPacketsSplit != null;
        // read-only accessor for MCP tools (WDE.PacketViewer.Mcp): total loaded packet count (split packets if splitting is enabled)
        /// <summary>The error a filter would show in the "Filtering error" box, or null when it is valid. For callers
        /// that must not open a modal dialog (MCP): parses the filter and evaluates it on the first packet.</summary>
        public string? ValidateFilter(string filter)
        {
            if (string.IsNullOrWhiteSpace(filter))
                return null;
            try
            {
                var evaluator = new DatabaseExpressionEvaluator(filter, new UniversalGuid(), packetStore);
                if (AllPackets.Count > 0)
                    evaluator.Evaluate(AllPackets[0]);
                return null;
            }
            catch (Exception e)
            {
                return e.Message;
            }
        }

        public int TotalPacketCount => (splitUpdate ? AllPacketsSplit : null)?.Count ?? AllPackets.Count;
        // read-only accessor for MCP tools (WDE.PacketViewer.Mcp): full parsed text of the given packet
        /// <summary>Also those which the filter hides, in the order of the sniff.</summary>
        public IEnumerable<PacketViewModel> PacketsOf(IReadOnlySet<int> ids) => AllPackets.Where(p => ids.Contains(p.Id));

        public Task<string> GetPacketTextAsync(PacketViewModel packet) => packetStore.GetTextAsync(packet);
        public ReadOnlyObservableCollection<string> MostRecentlySearched { get; }
        public ObservableCollection<ActionReasonPredictionViewModel> Predictions { get; } = new();
        public ObservableCollection<PossibleActionViewModel> PossibleActions { get; } = new();
        public ObservableCollection<DetectedActionViewModel> DetectedActions { get; } = new();
        public ObservableCollection<DetectedEventViewModel> DetectedEvents { get; } = new();
        private ulong sniffGameBuild;
        /// <summary>The major version of the client which made the sniff, 0 = not known.</summary>
        public uint ClientMajorVersion { get; private set; }
        
        public IFilterData FilterData { get; set; } = new FilterData();
        public ICommand ToggleFindCommand { get; }
        public ICommand CloseFindCommand { get; }
        public AsyncAutoCommand<string> FindPreviousCommand { get; }
        public AsyncAutoCommand<string> FindNextCommand { get; }
        public AsyncAutoCommand OpenFilterDialogCommand { get; }
        public DelegateCommand<int?> JumpToPacketCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> ExcludeGuidCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> IncludeGuidCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> ExcludeOpcodeCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> IncludeOpcodeCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> ExcludeEntryCommand { get; }
        public AsyncAutoCommand<PacketViewModel?> IncludeEntryCommand { get; }
        public AsyncAutoCommand FindRelatedPacketsCommands { get; }

        public AsyncAutoCommand<PacketViewModel?> ShowInReplayCommand { get; }
        public AsyncAutoCommand ExplainSelectedPacketCommand { get; }
        public AsyncAutoCommand GoToPacketCommand { get; }
        public ICommand OpenSuggestionsCommand { get; }
        public ICommand OpenHelpCommand { get; }
        public IAsyncCommand SaveToFileCommand { get; }
        public AsyncCommand ApplyFilterCommand { get; }
        public INativeTextDocument SelectedPacketPreview { get; }
        public INativeTextDocument FilterText { get; }
        public string Title { get; }
        public ImageUri? Icon => new ImageUri("Icons/document_sniff.png");
        public DelegateCommand UndoCommand { get; }
        public DelegateCommand RedoCommand { get; }
        public ICommand Undo => UndoCommand;
        public ICommand Redo => RedoCommand;
        public ICommand Copy => AlwaysDisabledCommand.Command;
        public ICommand Cut => AlwaysDisabledCommand.Command;
        public ICommand Paste => AlwaysDisabledCommand.Command;
        public IAsyncCommand Save => AlwaysDisabledAsyncCommand.Command;
        public IAsyncCommand? CloseCommand { get; set; }
        public bool CanClose => true;
        public bool IsModified => false;
        public IHistoryManager? History { get; }
        public UpdateHistoryViewModel UpdateHistoryViewModel { get; }
        public ISolutionItem SolutionItem { get; }
        public Task<IQuery> GenerateQuery() => Task.FromResult(Queries.Empty(DataDatabaseType.World));

        public bool ShowExportToolbarButtons => false;
    }
}