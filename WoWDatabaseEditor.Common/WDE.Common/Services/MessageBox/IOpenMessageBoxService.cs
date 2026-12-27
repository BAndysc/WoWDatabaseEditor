using System.Collections.Generic;
using WDE.Module.Attributes;

namespace WDE.Common.Services.MessageBox;

/// <summary>The message box which waits for an answer of the user, for those who can't see the screen.</summary>
[UniqueProvider]
public interface IOpenMessageBoxService
{
    /// <summary>null when nothing is asked. Can be read from any thread</summary>
    OpenMessageBox? OpenMessageBox { get; }

    /// <summary>How many message boxes were asked for since the start, with the ones which still wait behind the open one. Can be read from any thread</summary>
    int RequestedCount { get; }
}

public sealed record OpenMessageBox(string Title, string MainInstruction, string Content, IReadOnlyList<string> Buttons);
