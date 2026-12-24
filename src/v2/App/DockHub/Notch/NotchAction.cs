namespace DockHub.Notch;

/// <summary>What a message in the notch offers to do: a button beside its words.</summary>
internal sealed record NotchAction(string Label, Action Run);
