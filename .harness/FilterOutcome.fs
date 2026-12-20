namespace Ghcp.Harness

module FilterOutcome =
    let line (filter: string) : string =
        sprintf "0 cases matched filter '%s'" filter

    let exitFor (matched: int) (filter: string option) : int option =
        if filter.IsSome && matched = 0 then Some 1 else None
