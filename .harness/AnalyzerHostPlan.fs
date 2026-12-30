namespace Ghcp.Harness

open System.Text.Json

module AnalyzerHostPlan =

    let private writeStrings (writer: Utf8JsonWriter) (name: string) (values: string list) =
        writer.WriteStartArray(name)
        for value in values do writer.WriteStringValue value
        writer.WriteEndArray()

    let writePlan (writer: Utf8JsonWriter) (repoRoot: string) (scanRoot: string) (guard: string) (fixtureMode: bool) projects files
                              (bannedBase: Map<string, string>) (scrapeBase: Map<string, string>)
                              (fsharpProjects: HostFSharpProject list) selfTestCases matrixSources (loaderPath: string) loaderReferences =
        writer.WriteStartObject()
        writer.WriteString("repoRoot", repoRoot)
        writer.WriteString("scanRoot", scanRoot)
        writer.WriteString("guard", guard)
        writer.WriteBoolean("fixtureMode", fixtureMode)
        writer.WriteString("loaderPath", loaderPath)
        writeStrings writer "loaderReferences" loaderReferences
        writeStrings writer "selfTestCases" selfTestCases
        writeStrings writer "matrixSources" matrixSources
        writer.WriteStartArray("projects")
        for project: ProjectQuery in projects do
            writer.WriteStartObject()
            writer.WriteString("relativePath", project.RelativePath)
            writer.WriteString("fullPath", project.FullPath)
            writer.WriteString("configuration", project.Configuration)
            writer.WriteString("rid", project.Rid)
            writer.WriteStartObject("properties")
            for KeyValue(name, value) in project.Properties do writer.WriteString(name, value)
            writer.WriteEndObject()
            writer.WriteStartArray("compile")
            for fullPath, relative, generated in project.CompileFiles do
                writer.WriteStartObject()
                writer.WriteString("fullPath", fullPath)
                writer.WriteString("relativePath", relative)
                writer.WriteBoolean("generated", generated)
                writer.WriteEndObject()
            writer.WriteEndArray()
            writer.WriteStartArray("references")
            for path, reference, sourceTarget, aliases in project.References do
                writer.WriteStartObject()
                writer.WriteString("path", path)
                writer.WriteString("referenceSourceTarget", sourceTarget)
                reference |> Option.iter (fun value -> writer.WriteString("project", value))
                aliases |> Option.iter (fun value -> writer.WriteString("aliases", value))
                project.ReferenceIdentities.TryFind path |> Option.iter (fun value -> writer.WriteString("identity", value))
                writer.WriteEndObject()
            writer.WriteEndArray()
            writeStrings writer "analyzers" project.Analyzers
            writeStrings writer "additionalFiles" project.AdditionalFiles
            writeStrings writer "editorConfigFiles" project.EditorConfigFiles
            writer.WriteStartObject("snapshots")
            for KeyValue(path, source) in project.Snapshots do writer.WriteString(path, source)
            writer.WriteEndObject()
            writer.WriteEndObject()
        writer.WriteEndArray()
        writer.WriteStartArray("files")
        for file: HostFilePlan in files do
            writer.WriteStartObject()
            writer.WriteString("fullPath", file.FullPath)
            writer.WriteString("relativePath", file.RelativePath)
            writer.WriteString("area", file.Area)
            writer.WriteString("kind", file.Kind)
            writer.WriteBoolean("isPlatformFile", file.IsPlatformFile)
            file.Owner |> Option.iter (fun owner -> writer.WriteString("owner", owner))
            writer.WriteEndObject()
        writer.WriteEndArray()
        for key, documents in [ "bannedBaseLines", bannedBase; "scrapeBase", scrapeBase ] do
            writer.WriteStartObject(key)
            for KeyValue(name, contents) in documents do writer.WriteString(name, contents)
            writer.WriteEndObject()
        writer.WriteStartArray("fsharpProjects")
        for project in fsharpProjects do
            writer.WriteStartObject()
            writer.WriteString("relativePath", project.RelativePath)
            writer.WriteString("fullPath", project.FullPath)
            writeStrings writer "compileFiles" project.CompileFiles
            writeStrings writer "references" project.References
            writeStrings writer "defines" project.Defines
            writeStrings writer "otherOptions" project.OtherOptions
            writer.WriteEndObject()
        writer.WriteEndArray()
        writer.WriteEndObject()

    let writePlanJson repoRoot scanRoot guard fixtureMode projects files bannedBase scrapeBase fsharpProjects cases matrixSources loader references =
        HostJson.encode (fun writer ->
            writePlan writer repoRoot scanRoot guard fixtureMode projects files bannedBase scrapeBase fsharpProjects cases matrixSources loader references)
