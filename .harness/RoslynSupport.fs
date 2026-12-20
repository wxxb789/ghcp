namespace Ghcp.Harness

module RoslynSupport =
    /// True when the selected compiler's latest language version is below the project's supported maximum.
    let behind (latest: System.Version) (supported: System.Version) : bool = latest < supported
