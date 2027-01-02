using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>How big the models of creatures are: from how far they hit, and how near others come.</summary>
[AutoRegister]
[SingleInstance]
public class ModelSizeExtractor : ISniffCandidateExtractor
{
    public const string CandidateKind = "model";
    /// <summary>The same from so many is no chance.</summary>
    private const int SureCreatures = 2;

    private readonly ICachedDatabaseProvider database;
    private readonly IModelSizeProvider? models;

    public ModelSizeExtractor(ICachedDatabaseProvider database, IEnumerable<IModelSizeProvider> models)
    {
        this.database = database;
        this.models = models.FirstOrDefault();
    }

    public string Kind => CandidateKind;
    public string Description => "Sizes of creature models (bounding radius and combat reach: how near others come, and from how far it hits) which are not as in the database";

    /// <summary>For the reader of the suggestion.</summary>
    public sealed record SeenModel(uint Model, ModelSize Sniff, ModelSize Database, int Creatures);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (models == null)
            return;
        // (the server gives the pets of players other sizes)
        var seen = context.Creatures.Where(c => context.PlayerSummons.Of(c.Entry) == null && !c.First.SummonedByPlayer && c.First is { DisplayId: > 0, ModelSize: not null });
        foreach (var creatures in seen.GroupBy(c => (uint)c.First.DisplayId!.Value))
        {
            token.ThrowIfCancellationRequested();
            if (await database.GetCreatureModelInfo(creatures.Key) is not { IsSizeKnown: true } known || ModelSize.Usual([.. creatures.Select(c => c.First.ModelSize!.Value)]) is not { } size)
                continue;
            var current = new ModelSize(known.BoundingRadius, known.CombatReach);
            var (isNewer, isOlder) = (creatures.All(c => context.AgeOf(c).IsNewer), creatures.All(c => context.AgeOf(c).IsOlder));
            // (many models of newer clients are told without a reach: then the other number is a known one)
            var isUnknown = isOlder ? current is { CombatReach: 0, BoundingRadius: 0 } : current.CombatReach == 0 || current.BoundingRadius == 0 && size.BoundingRadius != null;
            // (models of other clients often have another size, e.g. with the scale of the model in it: that tells nothing about this core)
            if (size.IsLike(current) || (isNewer || isOlder) && !isUnknown && !context.IncludeExisting)
                continue;
            result.Add(Suggest(creatures.Key, [.. creatures], size, current, isUnknown, isNewer));
        }
    }

    private SniffCandidate Suggest(uint model, IReadOnlyList<SniffedObject> creatures, ModelSize size, ModelSize current, bool isUnknown, bool isNewer)
    {
        var other = size.FindOther(creatures.GroupBy(c => c.Entry, c => c.First.ModelSize!.Value));
        var entries = creatures.CountBy(c => c.Entry).OrderByDescending(c => c.Value).Select(c => c.Key).ToList();
        var notes = new List<string>
        {
            other is { } bigger ? $"Most creatures with this model have it, but not {NameOf(bigger)}: the server gives some entries a scale which it does not tell, so nobody knows which size is the one of the model. Nothing is written"
                : $"The same for all creatures with this model, here {entries.First(ShownItems.InNote, NameOf)}. The scale of the creature is taken out"
        };
        if (isNewer)
            notes.Add(isUnknown ? "The sniff is of a newer client, but the database knows no size at all" : "The sniff is of a newer client: the model can have got another size later");
        return new SniffCandidate
        {
            Id = $"{CandidateKind}:{model}", Kind = Kind, Entry = entries[0], Notes = notes,
            SniffGuids = [.. creatures.Select(c => c.GuidString).Take(SniffCandidate.MaxGuids)],
            Packets = [.. creatures.Select(c => c.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets)],
            Confidence = other != null ? ExtractionConfidence.Low : isNewer ? isUnknown ? ExtractionConfidence.Medium : ExtractionConfidence.Low
                : creatures.Count >= SureCreatures ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"Model {model} of {NameOf(entries[0])}: {Describe(size)}, in the database {Describe(current)}",
            Details = new SeenModel(model, size, current, creatures.Count),
            CreateQuery = other != null ? null : _ => Task.FromResult<IQuery?>(models!.SetSize(model, size.BoundingRadius, size.CombatReach, database.GetCachedCreatureTemplate(entries[0])?.Name))
        };
    }

    private string NameOf(uint entry) => $"{database.GetCachedCreatureTemplate(entry)?.Name ?? "unknown"} ({entry})";

    private static string Describe(ModelSize size) => string.Create(CultureInfo.InvariantCulture, $"{(size.BoundingRadius is { } radius ? $"radius {radius:0.###}, " : "")}reach {size.CombatReach:0.###}");
}
