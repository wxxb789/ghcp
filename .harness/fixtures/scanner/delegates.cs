using System;
using System.Collections.Generic;

namespace Ghcp.ScannerCases.Delegates;

public delegate (int Code, string Text) OutcomeFactory(int seed);

public delegate TValue Projection<in TInput, out TValue>(TInput value);

public delegate List<TItem> BatchBuilder<TItem>(IReadOnlyList<TItem> items) where TItem : class;

public delegate void Notifier<TPayload>(TPayload payload) where TPayload : notnull;
