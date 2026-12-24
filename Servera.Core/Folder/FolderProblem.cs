namespace Servera.Core.Folder;

/// <summary>Why a folder cannot be sent, in a sentence for the person who dropped it.</summary>
public sealed class FolderProblem(string text) : Exception(text);
