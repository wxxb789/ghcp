# ghcp

`ghcp` is a ground-up .NET 11 Native AOT rewrite of
[ghc-proxy](https://github.com/wxxb789/ghc-proxy): a local proxy that exposes
GitHub Copilot's upstream API as OpenAI- and Anthropic-compatible endpoints.

Status: bootstrapping. Design and goals land through pull requests under
`docs/` and `goals/`.

Not affiliated with GitHub. The upstream API is undocumented and may change.

## Microsoft 365 broker

```text
ghcp m365 status --json
ghcp m365 accounts --auth-backends winrt
ghcp m365 token --account user@example.com
ghcp m365 login --account user@example.com
```

Windows uses the in-process WAM broker. Linux and macOS report that the Windows token
broker is required. `token` and `login` show only the backend, token length, and expiry.
This CLI does not configure or start an M365 gateway route.

## License

MIT
