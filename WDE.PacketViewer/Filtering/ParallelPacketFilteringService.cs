using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DynamicData.Binding;
using WDE.Module.Attributes;
using WDE.PacketViewer.Services;
using WDE.PacketViewer.Utils;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Filtering
{
    [AutoRegister]
    [SingleInstance]
    public class ParallelPacketFilteringService : IPacketFilteringService
    {
        /// <summary>The objects of a filter, to look for all of them in a text at once</summary>
        private readonly struct ObjectSearch
        {
            private readonly SearchValues<string>? included;
            private readonly SearchValues<string>? excluded;

            public ObjectSearch(IReadOnlyFilterData? filterData)
            {
                included = Create(filterData?.IncludedGuids);
                excluded = Create(filterData?.ExcludedGuids);
            }

            private static SearchValues<string>? Create(IReadOnlySet<UniversalGuid>? guids) => guids is { Count: > 0 }
                ? SearchValues.Create(guids.Select(guid => guid.ToHexString()).ToArray(), StringComparison.Ordinal)
                : null;

            public bool Accepts(IPacketViewModelStore store, PacketViewModel packet, IReadOnlyFilterData filterData)
            {
                if (included != null)
                    return packet.MainActor is { } actor && filterData.IncludedGuids!.Contains(actor) || store.GetText(packet).AsSpan().ContainsAny(included);
                return excluded == null || !store.GetText(packet).AsSpan().ContainsAny(excluded);
            }
        }

        // (a set which got empty, because the last one of it was hidden, asks for nobody: it isn't a filter any more)
        private static bool AcceptFilterData(IPacketViewModelStore store, PacketViewModel packet, IReadOnlyFilterData filterData, in ObjectSearch objects)
        {
            if (filterData.ForceIncludePacketNumbers != null && filterData.ForceIncludePacketNumbers.Contains(packet.Id))
                return true;

            if (filterData.MinPacketNumber.HasValue && packet.Id < filterData.MinPacketNumber.Value)
                return false;
            if (filterData.MaxPacketNumber.HasValue && packet.Id > filterData.MaxPacketNumber.Value)
                return false;

            if (filterData.IncludedEntries is { Count: > 0 } includedEntries)
            {
                if (!includedEntries.Contains(packet.Entry))
                    return false;
            }
            else if (filterData.ExcludedEntries != null && filterData.ExcludedEntries.Contains(packet.Entry))
                return false;

            if (filterData.IncludedOpcodes is { Count: > 0 } includedOpcodes)
            {
                if (!includedOpcodes.Contains(packet.Opcode) && !StartsWithAny(packet, filterData.IncludedOpcodesWildcards))
                    return false;
            }
            else if (filterData.ExcludedOpcodes != null && filterData.ExcludedOpcodes.Contains(packet.Opcode))
                return false;

            if (StartsWithAny(packet, filterData.ExcludedOpcodesWildcards))
                return false;

            return objects.Accepts(store, packet, filterData);
        }

        private static bool StartsWithAny(PacketViewModel packet, IEnumerable<string>? prefixes)
        {
            if (prefixes != null)
                foreach (var prefix in prefixes)
                    if (packet.Opcode.StartsWith(prefix, StringComparison.Ordinal))
                        return true;
            return false;
        }

        public bool IsMatched(PacketViewModel packet, IPacketViewModelStore store, string filter, IReadOnlyFilterData? filterData)
        {
            if (string.IsNullOrEmpty(filter))
            {
                if (filterData == null)
                {
                    return true;
                }
                else
                {
                    return AcceptFilterData(store, packet, filterData, new ObjectSearch(filterData));
                }
            }
            else
            {
                var playerGuid = new UniversalGuid(); // playerLogin?.PlayerGuid ?? new UniversalGuid()
                if (filterData == null || AcceptFilterData(store, packet, filterData, new ObjectSearch(filterData)))
                {
                    try
                    {
                        // inside the try: an invalid filter throws already while parsing
                        var evaluator = new DatabaseExpressionEvaluator(filter, playerGuid, store);
                        return evaluator.Evaluate(packet).Boolean is true;
                    }
                    catch (Exception)
                    {
                        return true; // i.e. when the fitler is invalid
                    }
                }
            }

            return false;
        }

        public async Task<IReadOnlyList<PacketViewModel>?> Filter(IReadOnlyList<PacketViewModel> all,
            IPacketViewModelStore store,
            string filter, 
            IReadOnlyFilterData? filterData,
            CancellationToken cancellationToken,
            IProgress<float> progress)
        {
            int count = all.Count;
            // done at once: a sniff is filtered before it is loaded, and the loading doesn't wait
            if (count == 0)
                return all;
            int threads = Environment.ProcessorCount;
            int packetsPerThread = count / threads;
            progress.Report(0);
            var objects = new ObjectSearch(filterData);

            if (string.IsNullOrEmpty(filter))
            {
                // fast hot path
                if (filterData == null)
                {
                    return all;
                }
                else
                {
                    // the texts of the packets can have to be read
                    return await Task.Run(() =>
                    {
                        var accepted = new List<PacketViewModel>();
                        foreach (var packet in all)
                        {
                            if (cancellationToken.IsCancellationRequested)
                                return null;
                            if (AcceptFilterData(store, packet, filterData, in objects))
                                accepted.Add(packet);
                        }
                        return accepted;
                    }).ConfigureAwait(true);
                }
            }
            else
            {
                PacketPlayerLogin? playerLogin = FindPlayerLogin(all);
                
                Task[] tasks = new Task[threads];
                PacketViewModel[]?[] partialResults = new PacketViewModel[]?[threads];
                int[] partialResultsCount = new int[threads];
            
                for (int j = 0; j < threads; ++j)
                {
                    int CPU = j;
                    tasks[j] = Task.Run(() =>
                    {
                        var evaluator = new DatabaseExpressionEvaluator(filter, playerLogin?.PlayerGuid ?? new UniversalGuid(), store);
                        var partialResult = ArrayPool<PacketViewModel>.Shared.Rent(packetsPerThread);
                        var partialResultIndex = 0;
                        var upTo = CPU == threads - 1 ? count : (CPU + 1) * packetsPerThread;
                    
                        for (int index = CPU * packetsPerThread; index < upTo; ++index)
                        {
                            if (filterData == null || AcceptFilterData(store, all[index], filterData, in objects))
                            {
                                if (evaluator.Evaluate(all[index]).Boolean is true)
                                    partialResult[partialResultIndex++] = all[index];
                            }
                            
                            if (cancellationToken.IsCancellationRequested)
                                break;

                            if (CPU == 0)
                            {
                                if (index % 10000 == 0)
                                    progress.Report(1.0f * index / packetsPerThread);
                            }
                        }

                        if (cancellationToken.IsCancellationRequested)
                        {
                            partialResults[CPU] = null;
                            ArrayPool<PacketViewModel>.Shared.Return(partialResult);
                            return;
                        }

                        partialResultsCount[CPU] = partialResultIndex;
                        partialResults[CPU] = partialResult;
                    }, cancellationToken);
                }
            
                await Task.WhenAll(tasks).ConfigureAwait(true);
                
                progress.Report(1);

                if (cancellationToken.IsCancellationRequested)
                    return null;

                var filtered = new List<PacketViewModel>(partialResultsCount.Sum());
                for (int thread = 0; thread < threads; ++thread)
                {
                    if (partialResults[thread] != null)
                    {
                        for (int i = 0; i < partialResultsCount[thread]; ++i)
                        {
                            filtered.Add(partialResults[thread]![i]);
                        }
                        ArrayPool<PacketViewModel>.Shared.Return(partialResults[thread]!);
                    }
                }
                return filtered;
            }
        }

        private PacketPlayerLogin? FindPlayerLogin(IReadOnlyList<PacketViewModel> all)
        {
            // CMSG_PLAYER_LOGIN should always be in the beginning, no point in traversing whole sniff
            for (int i = 0; i < Math.Min(2000, all.Count); ++i)
                if (all[i].Packet.KindCase == PacketHolder.KindOneofCase.PlayerLogin)
                    return all[i].Packet.PlayerLogin;
            return null;
        }
    }
}