namespace Ghcp.Harness

open System
open System.IO

/// Runs a block with `Console.Out` and `Console.Error` redirected into buffers. The self-test's CLI
/// cases dispatch commands in this process, so the capture is serialized: one case's output can
/// neither be swallowed by nor leak into another's.
module ConsoleCapture =

    let private gate = obj()

    let run (action: unit -> 'T) : 'T * string * string =
        lock gate (fun () ->
            use output = new StringWriter()
            use error = new StringWriter()
            let stdout, stderr = Console.Out, Console.Error

            let value =
                try
                    Console.SetOut output
                    Console.SetError error
                    action ()
                finally
                    Console.SetOut stdout
                    Console.SetError stderr

            value, output.ToString(), error.ToString())
