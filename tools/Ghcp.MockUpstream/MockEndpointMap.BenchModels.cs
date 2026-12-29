using System.Text;

namespace Ghcp.MockUpstream;

public static partial class MockEndpointMap
{
    public static byte[] BenchModelsBody() =>
        Encoding.UTF8.GetBytes(
            Encoding.UTF8.GetString(ModelsBody).Replace(
                """{"id":"mock-responses-only","name":"Mock Responses Only","supported_endpoints":["/responses"],"capabilities":{"tokenizer":"mock_unknown","supports":{"reasoning_effort":["low","medium","high"]}}}""",
                """{"id":"mock-responses-only","name":"Mock Responses Only","supported_endpoints":["/responses"],"capabilities":{"tokenizer":"mock_unknown","supports":{"reasoning_effort":["low","medium","high"]},"limits":{"max_prompt_tokens":200000,"max_output_tokens":32000}}}""",
                StringComparison.Ordinal));
}
