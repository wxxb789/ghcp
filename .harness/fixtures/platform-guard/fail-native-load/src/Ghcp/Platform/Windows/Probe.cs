using System.Runtime.InteropServices;
class Probe { nint Map(string path) => NativeLibrary.Load(path); }
