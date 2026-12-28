using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WowPacketParser.Proto;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Utils;

/// <summary>The row of npc_text from what the server sent: up to eight broadcast texts with their probabilities.</summary>
public static class SniffNpcText
{
    private const int Count = 8;

    public static AbstractBroadcastText BroadcastTextOf(in PacketDbReplyBroadcastText b) =>
        new AbstractBroadcastText()
        {
            Id = b.Id,
            Language = (uint)b.Language,
            Text = b.Text0.ToString(),
            Text1 = b.Text1.ToString(),
            EmoteId1 = b.Emotes[0].EmoteId,
            EmoteId2 = b.Emotes[1].EmoteId,
            EmoteId3 = b.Emotes[2].EmoteId,
            EmoteDelay1 = b.Emotes[0].Delay,
            EmoteDelay2 = b.Emotes[1].Delay,
            EmoteDelay3 = b.Emotes[2].Delay,
            SoundEntriesId = b.Sounds[0],
            EmotesId = b.EmotesId,
            Flags = b.Flags
        };

    public static async Task<AbstractNpcTextFull> Create(uint id, IReadOnlyList<NpcTextOption> texts, Func<uint, Task<IBroadcastText?>> getBroadcastText)
    {
        var b = new IBroadcastText?[Count];
        for (int i = 0; i < Count && i < texts.Count; ++i)
            b[i] = await getBroadcastText(texts[i].BroadcastText);
        // from the packet: the text itself can be unknown
        int BroadcastText(int index) => index < texts.Count ? (int)texts[index].BroadcastText : 0;
        float Probability(int index) => index < texts.Count ? texts[index].Probability : 0;
        return new AbstractNpcTextFull
        {
            Id = id,

            Text0_0 = b[0]?.Text,
            Text0_1 = b[0]?.Text1,
            BroadcastTextID0 = BroadcastText(0),
            Lang0 = (byte?)b[0]?.Language ?? 0,
            Probability0 = Probability(0),
            EmoteDelay0_0 = b[0]?.EmoteDelay1 ?? 0,
            Emote0_0 = b[0]?.EmoteId1 ?? 0,
            EmoteDelay0_1 = b[0]?.EmoteDelay2 ?? 0,
            Emote0_1 = b[0]?.EmoteId2 ?? 0,
            EmoteDelay0_2 = b[0]?.EmoteDelay3 ?? 0,
            Emote0_2 = b[0]?.EmoteId3 ?? 0,

            Text1_0 = b[1]?.Text,
            Text1_1 = b[1]?.Text1,
            BroadcastTextID1 = BroadcastText(1),
            Lang1 = (byte?)b[1]?.Language ?? 0,
            Probability1 = Probability(1),
            EmoteDelay1_0 = b[1]?.EmoteDelay1 ?? 0,
            Emote1_0 = b[1]?.EmoteId1 ?? 0,
            EmoteDelay1_1 = b[1]?.EmoteDelay2 ?? 0,
            Emote1_1 = b[1]?.EmoteId2 ?? 0,
            EmoteDelay1_2 = b[1]?.EmoteDelay3 ?? 0,
            Emote1_2 = b[1]?.EmoteId3 ?? 0,

            Text2_0 = b[2]?.Text,
            Text2_1 = b[2]?.Text1,
            BroadcastTextID2 = BroadcastText(2),
            Lang2 = (byte?)b[2]?.Language ?? 0,
            Probability2 = Probability(2),
            EmoteDelay2_0 = b[2]?.EmoteDelay1 ?? 0,
            Emote2_0 = b[2]?.EmoteId1 ?? 0,
            EmoteDelay2_1 = b[2]?.EmoteDelay2 ?? 0,
            Emote2_1 = b[2]?.EmoteId2 ?? 0,
            EmoteDelay2_2 = b[2]?.EmoteDelay3 ?? 0,
            Emote2_2 = b[2]?.EmoteId3 ?? 0,

            Text3_0 = b[3]?.Text,
            Text3_1 = b[3]?.Text1,
            BroadcastTextID3 = BroadcastText(3),
            Lang3 = (byte?)b[3]?.Language ?? 0,
            Probability3 = Probability(3),
            EmoteDelay3_0 = b[3]?.EmoteDelay1 ?? 0,
            Emote3_0 = b[3]?.EmoteId1 ?? 0,
            EmoteDelay3_1 = b[3]?.EmoteDelay2 ?? 0,
            Emote3_1 = b[3]?.EmoteId2 ?? 0,
            EmoteDelay3_2 = b[3]?.EmoteDelay3 ?? 0,
            Emote3_2 = b[3]?.EmoteId3 ?? 0,

            Text4_0 = b[4]?.Text,
            Text4_1 = b[4]?.Text1,
            BroadcastTextID4 = BroadcastText(4),
            Lang4 = (byte?)b[4]?.Language ?? 0,
            Probability4 = Probability(4),
            EmoteDelay4_0 = b[4]?.EmoteDelay1 ?? 0,
            Emote4_0 = b[4]?.EmoteId1 ?? 0,
            EmoteDelay4_1 = b[4]?.EmoteDelay2 ?? 0,
            Emote4_1 = b[4]?.EmoteId2 ?? 0,
            EmoteDelay4_2 = b[4]?.EmoteDelay3 ?? 0,
            Emote4_2 = b[4]?.EmoteId3 ?? 0,

            Text5_0 = b[5]?.Text,
            Text5_1 = b[5]?.Text1,
            BroadcastTextID5 = BroadcastText(5),
            Lang5 = (byte?)b[5]?.Language ?? 0,
            Probability5 = Probability(5),
            EmoteDelay5_0 = b[5]?.EmoteDelay1 ?? 0,
            Emote5_0 = b[5]?.EmoteId1 ?? 0,
            EmoteDelay5_1 = b[5]?.EmoteDelay2 ?? 0,
            Emote5_1 = b[5]?.EmoteId2 ?? 0,
            EmoteDelay5_2 = b[5]?.EmoteDelay3 ?? 0,
            Emote5_2 = b[5]?.EmoteId3 ?? 0,

            Text6_0 = b[6]?.Text,
            Text6_1 = b[6]?.Text1,
            BroadcastTextID6 = BroadcastText(6),
            Lang6 = (byte?)b[6]?.Language ?? 0,
            Probability6 = Probability(6),
            EmoteDelay6_0 = b[6]?.EmoteDelay1 ?? 0,
            Emote6_0 = b[6]?.EmoteId1 ?? 0,
            EmoteDelay6_1 = b[6]?.EmoteDelay2 ?? 0,
            Emote6_1 = b[6]?.EmoteId2 ?? 0,
            EmoteDelay6_2 = b[6]?.EmoteDelay3 ?? 0,
            Emote6_2 = b[6]?.EmoteId3 ?? 0,

            Text7_0 = b[7]?.Text,
            Text7_1 = b[7]?.Text1,
            BroadcastTextID7 = BroadcastText(7),
            Lang7 = (byte?)b[7]?.Language ?? 0,
            Probability7 = Probability(7),
            EmoteDelay7_0 = b[7]?.EmoteDelay1 ?? 0,
            Emote7_0 = b[7]?.EmoteId1 ?? 0,
            EmoteDelay7_1 = b[7]?.EmoteDelay2 ?? 0,
            Emote7_1 = b[7]?.EmoteId2 ?? 0,
            EmoteDelay7_2 = b[7]?.EmoteDelay3 ?? 0,
            Emote7_2 = b[7]?.EmoteId3 ?? 0
        };
    }
}
