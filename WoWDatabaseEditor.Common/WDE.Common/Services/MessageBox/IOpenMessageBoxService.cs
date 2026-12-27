using System.Collections.Generic;
using WDE.Module.Attributes;

namespace WDE.Common.Services.MessageBox;

/// <summary>The message box which waits for an answer of the user, for those who can't see the screen.</summary>
[UniqueProvider]
public interface IOpenMessageBoxService
{
    /// <summary>null when nothing is asked. Can be read from any thread</summary>
    OpenMessageBox? OpenMessageBox { get; }
}

public sealed record OpenMessageBox(string Title, string MainInstruction, string Content, IReadOnlyList<string> Buttons);
