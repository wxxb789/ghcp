namespace Ghcp.Harness

open System
open System.Collections.Generic
open System.IO
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
open Microsoft.CodeAnalysis

/// Metadata references are keyed by path and replaced when their file identity changes, so a warm
/// analyzer host never accumulates one reference per edited input.
module MetadataReferences =

    let private cache = Dictionary<string, struct (string * PortableExecutableReference)>(StringComparer.Ordinal)
    let private gate = obj()

    let read (path: string) : string =
        use stream = File.OpenRead path
        use pe = new PEReader(stream, PEStreamOptions.LeaveOpen)
        let reader = pe.GetMetadataReader()
        let stamp mvid = sprintf "%O/%d/%d" mvid stream.Length (File.GetLastWriteTimeUtc(stream.SafeFileHandle).Ticks)
        let identity = stamp (reader.GetGuid(reader.GetModuleDefinition().Mvid))
        lock gate (fun () ->
            match cache.TryGetValue path with
            | true, struct (cachedIdentity, _) when cachedIdentity = identity -> ()
            | _ ->
                stream.Position <- 0L
                let metadata = AssemblyMetadata.CreateFromStream(stream, PEStreamOptions.LeaveOpen ||| PEStreamOptions.PrefetchMetadata)
                if stamp (metadata.GetModules().[0].GetModuleVersionId()) <> identity then
                    metadata.Dispose()
                    failwithf "metadata reference '%s' changed while it was being read" path
                cache.[path] <- struct (identity, metadata.GetReference(filePath = path)))
        identity

    let require (path: string) (expected: string option) (identity: string) =
        if expected <> Some identity then
            failwithf "metadata reference '%s' changed since the MSBuild query or has no captured identity" path

    let reference (path: string) (identity: string) : PortableExecutableReference =
        lock gate (fun () ->
            match cache.TryGetValue path with
            | true, struct (cachedIdentity, reference) when cachedIdentity = identity -> reference
            | _ -> failwithf "metadata reference '%s' has no cached identity %s" path identity)
