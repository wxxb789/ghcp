namespace Ghcp.Harness

open System
open System.Diagnostics
open System.Text.Json

/// The server reports its own memory with each response. `dotnet fsi` may run the SDK host as a
/// grandchild, so the process the launcher started is not the scan process; the child has to read
/// its own counters.
module HostMemory =

    let private gate = obj()
    let mutable private sampledWorkingSet = 0L
    let mutable private sampledPrivate = 0L

    /// Folds the current process reading into the high-water marks. Called after each project
    /// compilation and once per response, so a long scan reports what it reached, not what is left.
    let sample () =
        try
            use current = Process.GetCurrentProcess()
            let workingSet = current.WorkingSet64
            let privateBytes = current.PrivateMemorySize64
            lock gate (fun () ->
                sampledWorkingSet <- max sampledWorkingSet workingSet
                sampledPrivate <- max sampledPrivate privateBytes)
        with _ -> ()

    let private peakWorkingSet () =
        // Windows keeps a true peak; where the counter is absent the samples stand alone.
        try
            use current = Process.GetCurrentProcess()
            max sampledWorkingSet current.PeakWorkingSet64
        with _ -> sampledWorkingSet

    let writeJson (writer: Utf8JsonWriter) =
        sample ()
        writer.WriteStartObject("memory")
        writer.WriteNumber("peakWorkingSetBytes", peakWorkingSet ())
        writer.WriteNumber("peakPrivateBytes", sampledPrivate)
        writer.WriteEndObject()

    /// Drop what a request or evicted cell no longer needs instead of waiting for a later
    /// collection: fixture overlays are never cached and old cells' models are cleared first.
    let collectGarbage () =
        GC.Collect(2, GCCollectionMode.Forced, true, true)

    /// The live working set, so a batch can collect before its next tree instead of after a number of
    /// trees; this is the counter the analyzer budget check reads.
    let workingSet () =
        try
            use current = Process.GetCurrentProcess()
            current.WorkingSet64
        with _ -> 0L
