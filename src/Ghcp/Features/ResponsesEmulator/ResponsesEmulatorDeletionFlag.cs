namespace Ghcp.Features.ResponsesEmulator;

/// <summary>One live deletion tombstone stored after a response delete.</summary>
public readonly record struct ResponsesEmulatorDeletionFlag(bool Deleted, long DeletedAt, long ExpiresAt);
