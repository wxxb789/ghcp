using System.Runtime.InteropServices;
class Probe { bool Map(string path, out nint handle) => NativeLibrary . TryLoad (path, out handle); }
