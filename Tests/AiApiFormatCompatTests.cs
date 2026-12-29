using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LibmpvIptvClient.Services.Translation;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LibmpvIptvClient.Tests
{
    [TestClass]
    public class AiApiFormatCompatTests
    {
        private static AiChatRequest SampleRequest(bool stream = false) => new()
        {
            Model = "test-model",
            System = "You are a translator.",
            Messages = new List<AiMessage>
            {
                new() { Role = "user", Content = "Hello" },
                new()
                {
                    Role = "assistant",
                    Content = "Let me check",
                    ToolCalls = new List<AiToolCall>
                    {
                        new() { Id = "call_1", Name = "lookup", ArgumentsJson = "{\"term\":\"hello\"}" }
                    }
                },
                new() { Role = "tool", ToolCallId = "call_1", Content = "hi" }
            },
            Tools = new List<AiToolDefinition>
            {
                new() { Name = "lookup", Description = "Lookup a term", ParametersJson = "{\"type\":\"object\",\"properties\":{\"term\":{\"type\":\"string\"}}}" }
            },
            ToolChoice = "tool:lookup",
            MaxTokens = 512,
            Temperature = 0.2,
            StopSequences = new List<string> { "END" },
            Stream = stream
        };

        [TestMethod]
        public void Request_OpenAiChat_MapsMessagesToolsAndLimits()
        {
            using var doc = JsonDocument.Parse(AiApiFormatAdapter.BuildRequestBody(AiApiFormat.OpenAiChat, SampleRequest(true)));
            var root = doc.RootElement;
            Assert.AreEqual("test-model", root.GetProperty("model").GetString());
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
            Assert.AreEqual(512, root.GetProperty("max_tokens").GetInt32());
            Assert.AreEqual(0.2, root.GetProperty("temperature").GetDouble(), 0.0001);
            Assert.AreEqual("END", root.GetProperty("stop")[0].GetString());
            var messages = root.GetProperty("messages");
            Assert.AreEqual("system", messages[0].GetProperty("role").GetString());
            Assert.AreEqual("You are a translator.", messages[0].GetProperty("content").GetString());
            Assert.AreEqual("assistant", messages[2].GetProperty("role").GetString());
            Assert.AreEqual("call_1", messages[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
            Assert.AreEqual("lookup", messages[2].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString());
            Assert.AreEqual("tool", messages[3].GetProperty("role").GetString());
            Assert.AreEqual("call_1", messages[3].GetProperty("tool_call_id").GetString());
            var tool = root.GetProperty("tools")[0];
            Assert.AreEqual("function", tool.GetProperty("type").GetString());
            Assert.AreEqual("lookup", tool.GetProperty("function").GetProperty("name").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tool_choice").GetProperty("function").GetProperty("name").GetString());
        }

        [TestMethod]
        public void Request_Anthropic_MapsSystemBlocksAndDefaultMaxTokens()
        {
            using var doc = JsonDocument.Parse(AiApiFormatAdapter.BuildRequestBody(AiApiFormat.AnthropicMessages, SampleRequest()));
            var root = doc.RootElement;
            Assert.AreEqual("You are a translator.", root.GetProperty("system").GetString());
            Assert.AreEqual(512, root.GetProperty("max_tokens").GetInt32());
            Assert.AreEqual("END", root.GetProperty("stop_sequences")[0].GetString());
            var messages = root.GetProperty("messages");
            Assert.AreEqual("user", messages[0].GetProperty("role").GetString());
            Assert.AreEqual("assistant", messages[1].GetProperty("role").GetString());
            Assert.AreEqual("tool_use", messages[1].GetProperty("content")[1].GetProperty("type").GetString());
            Assert.AreEqual("lookup", messages[1].GetProperty("content")[1].GetProperty("name").GetString());
            Assert.AreEqual("hello", messages[1].GetProperty("content")[1].GetProperty("input").GetProperty("term").GetString());
            // Tool result is appended to the same user turn as the original user message? It follows assistant -> new user turn.
            Assert.AreEqual("user", messages[2].GetProperty("role").GetString());
            Assert.AreEqual("tool_result", messages[2].GetProperty("content")[0].GetProperty("type").GetString());
            Assert.AreEqual("call_1", messages[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tools")[0].GetProperty("name").GetString());
            Assert.AreEqual("object", root.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("type").GetString());
            Assert.AreEqual("tool", root.GetProperty("tool_choice").GetProperty("type").GetString());
            Assert.AreEqual("lookup", root.GetProperty("tool_choice").GetProperty("name").GetString());

            var minimal = new AiChatRequest { Model = "claude", Messages = { new AiMessage { Role = "user", Content = "Hi" } } };
            using var doc2 = JsonDocument.Parse(AiApiFormatAdapter.BuildRequestBody(AiApiFormat.AnthropicMessages, minimal));
            Assert.AreEqual(AiApiFormatAdapter.AnthropicDefaultMaxTokens, doc2.RootElement.GetProperty("max_tokens").GetInt32());
        }

        [TestMethod]
        public void Request_OpenAiResponses_MapsInstructionsInputAndTools()
        {
            using var doc = JsonDocument.Parse(AiApiFormatAdapter.BuildRequestBody(AiApiFormat.OpenAiResponses, SampleRequest(true)));
            var root = doc.RootElement;
            Assert.AreEqual("You are a translator.", root.GetProperty("instructions").GetString());
            Assert.IsTrue(root.GetProperty("stream").GetBoolean());
            Assert.AreEqual(512, root.GetProperty("max_output_tokens").GetInt32());
            var input = root.GetProperty("input");
            Assert.AreEqual("user", input[0].GetProperty("role").GetString());
            Assert.AreEqual("input_text", input[0].GetProperty("content")[0].GetProperty("type").GetString());
            Assert.AreEqual("Hello", input[0].GetProperty("content")[0].GetProperty("text").GetString());
            Assert.AreEqual("output_text", input[1].GetProperty("content")[0].GetProperty("type").GetString());
            Assert.AreEqual("function_call", input[2].GetProperty("type").GetString());
            Assert.AreEqual("call_1", input[2].GetProperty("call_id").GetString());
            Assert.AreEqual("function_call_output", input[3].GetProperty("type").GetString());
            var tool = root.GetProperty("tools")[0];
            Assert.AreEqual("function", tool.GetProperty("type").GetString());
            Assert.AreEqual("lookup", tool.GetProperty("name").GetString());
            Assert.AreEqual("function", root.GetProperty("tool_choice").GetProperty("type").GetString());
        }

        [TestMethod]
        public void Response_ParsesTextToolCallsFinishReasonAndUsage_AllFormats()
        {
            var chat = AiApiFormatAdapter.ParseResponse(AiApiFormat.OpenAiChat,
                "{\"id\":\"c1\",\"model\":\"m\",\"choices\":[{\"message\":{\"content\":\"你好\",\"tool_calls\":[{\"id\":\"t1\",\"function\":{\"name\":\"f\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2}}");
            Assert.AreEqual("你好", chat.Text);
            Assert.AreEqual("f", chat.ToolCalls[0].Name);
            Assert.AreEqual("tool_calls", chat.FinishReason);
            Assert.AreEqual(3, chat.InputTokens);
            Assert.AreEqual(2, chat.OutputTokens);

            var anthropic = AiApiFormatAdapter.ParseResponse(AiApiFormat.AnthropicMessages,
                "{\"id\":\"a1\",\"model\":\"m\",\"content\":[{\"type\":\"text\",\"text\":\"你好\"},{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"f\",\"input\":{\"x\":1}}],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":4,\"output_tokens\":5}}");
            Assert.AreEqual("你好", anthropic.Text);
            Assert.AreEqual("t1", anthropic.ToolCalls[0].Id);
            Assert.AreEqual("tool_calls", anthropic.FinishReason);
            Assert.AreEqual(4, anthropic.InputTokens);
            Assert.AreEqual(5, anthropic.OutputTokens);

            var responses = AiApiFormatAdapter.ParseResponse(AiApiFormat.OpenAiResponses,
                "{\"id\":\"r1\",\"model\":\"m\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"你好\"}]},{\"type\":\"function_call\",\"call_id\":\"t1\",\"name\":\"f\",\"arguments\":\"{\\\"x\\\":1}\"}],\"usage\":{\"input_tokens\":6,\"output_tokens\":7}}");
            Assert.AreEqual("你好", responses.Text);
            Assert.AreEqual("f", responses.ToolCalls[0].Name);
            Assert.AreEqual("tool_calls", responses.FinishReason);
            Assert.AreEqual(6, responses.InputTokens);
            Assert.AreEqual(7, responses.OutputTokens);
        }

        [TestMethod]
        public void StreamData_ParsesDeltasAndDone_AllFormats()
        {
            var chat = AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiChat,
                "{\"choices\":[{\"delta\":{\"content\":\"你\"}}]}");
            Assert.AreEqual("你", chat!.DeltaText);
            var chatTool = AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiChat,
                "{\"choices\":[{\"delta\":{\"tool_calls\":[{\"id\":\"t1\",\"function\":{\"name\":\"f\",\"arguments\":\"{\\\"a\\\"\"}}]}}]}");
            Assert.AreEqual("t1", chatTool!.ToolCallId);
            Assert.AreEqual("f", chatTool.ToolCallName);
            Assert.AreEqual("{\"a\"", chatTool.ToolArgumentsDelta);
            Assert.IsTrue(AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiChat, "[DONE]")!.Done);

            var anthropicStart = AiApiFormatAdapter.ParseStreamData(AiApiFormat.AnthropicMessages,
                "{\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"f\",\"input\":{}}}");
            Assert.AreEqual("t1", anthropicStart!.ToolCallId);
            var anthropicText = AiApiFormatAdapter.ParseStreamData(AiApiFormat.AnthropicMessages,
                "{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"你\"}}");
            Assert.AreEqual("你", anthropicText!.DeltaText);
            var anthropicArgs = AiApiFormatAdapter.ParseStreamData(AiApiFormat.AnthropicMessages,
                "{\"type\":\"content_block_delta\",\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"a\\\":\"}}");
            Assert.AreEqual("{\"a\":", anthropicArgs!.ToolArgumentsDelta);
            Assert.IsTrue(AiApiFormatAdapter.ParseStreamData(AiApiFormat.AnthropicMessages, "{\"type\":\"message_stop\"}")!.Done);
            Assert.AreEqual("boom", AiApiFormatAdapter.ParseStreamData(AiApiFormat.AnthropicMessages,
                "{\"type\":\"error\",\"error\":{\"message\":\"boom\"}}")!.ErrorMessage);

            var responsesText = AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiResponses,
                "{\"type\":\"response.output_text.delta\",\"delta\":\"好\"}");
            Assert.AreEqual("好", responsesText!.DeltaText);
            var responsesArgs = AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiResponses,
                "{\"type\":\"response.function_call_arguments.delta\",\"delta\":\"{\\\"a\\\":1}\"}");
            Assert.AreEqual("{\"a\":1}", responsesArgs!.ToolArgumentsDelta);
            var responsesDone = AiApiFormatAdapter.ParseStreamData(AiApiFormat.OpenAiResponses,
                "{\"type\":\"response.completed\",\"response\":{\"usage\":{\"input_tokens\":8,\"output_tokens\":9}}}");
            Assert.IsTrue(responsesDone!.Done);
            Assert.AreEqual(8, responsesDone.InputTokens);
            Assert.AreEqual(9, responsesDone.OutputTokens);
        }

        [TestMethod]
        public void EndpointAndAuth_MapPerFormat()
        {
            Assert.AreEqual("https://api.openai.com/v1/chat/completions", AiApiFormatAdapter.BuildEndpoint("https://api.openai.com/v1", AiApiFormat.OpenAiChat));
            Assert.AreEqual("https://api.anthropic.com/v1/messages", AiApiFormatAdapter.BuildEndpoint("https://api.anthropic.com", AiApiFormat.AnthropicMessages));
            Assert.AreEqual("https://api.anthropic.com/v1/messages", AiApiFormatAdapter.BuildEndpoint("https://api.anthropic.com/v1", AiApiFormat.AnthropicMessages));
            Assert.AreEqual("https://api.openai.com/v1/responses", AiApiFormatAdapter.BuildEndpoint("https://api.openai.com", AiApiFormat.OpenAiResponses));
            Assert.AreEqual("https://api.openai.com/v1/models", AiApiFormatAdapter.BuildModelsEndpoint("https://api.openai.com", AiApiFormat.OpenAiResponses));
            Assert.AreEqual("https://api.anthropic.com/v1/models", AiApiFormatAdapter.BuildModelsEndpoint("https://api.anthropic.com", AiApiFormat.AnthropicMessages));

            using var anthropicReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            AiApiFormatAdapter.ApplyAuthHeaders(anthropicReq, AiApiFormat.AnthropicMessages, "sk-ant");
            Assert.AreEqual("sk-ant", string.Join("", anthropicReq.Headers.GetValues("x-api-key")));
            Assert.AreEqual(AiApiFormatAdapter.AnthropicVersion, string.Join("", anthropicReq.Headers.GetValues("anthropic-version")));
            Assert.IsNull(anthropicReq.Headers.Authorization);

            using var openaiReq = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses");
            AiApiFormatAdapter.ApplyAuthHeaders(openaiReq, AiApiFormat.OpenAiResponses, "sk-openai");
            Assert.AreEqual("Bearer sk-openai", openaiReq.Headers.Authorization!.ToString());
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) => _handler = handler;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(_handler(request));
        }

        private static HttpResponseMessage SseResponse(string sse)
        {
            var content = new StringContent(sse, Encoding.UTF8);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }

        [TestMethod]
        public async Task Service_AnthropicAndResponses_NonStreamingAndStreaming()
        {
            var requests = new List<(string Url, string Body, string ApiKey, string Version)>();
            var http = new HttpClient(new StubHandler(request =>
            {
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                var url = request.RequestUri!.ToString();
                var key = request.Headers.TryGetValues("x-api-key", out var keys) ? string.Join("", keys) : "";
                var version = request.Headers.TryGetValues("anthropic-version", out var versions) ? string.Join("", versions) : "";
                requests.Add((url, body, key, version));
                if (url.EndsWith("/messages"))
                {
                    if (body.Contains("\"stream\":true"))
                    {
                        var sse = "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":5}}}\n\n" +
                                  "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"你\"}}\n\n" +
                                  "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"好\"}}\n\n" +
                                  "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";
                        return SseResponse(sse);
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"content\":[{\"type\":\"text\",\"text\":\"你好\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":5,\"output_tokens\":2}}", Encoding.UTF8, "application/json")
                    };
                }
                // /responses
                if (body.Contains("\"stream\":true"))
                {
                    var sse = "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"你\"}\n\n" +
                              "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"好\"}\n\n" +
                              "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"usage\":{\"input_tokens\":6,\"output_tokens\":2}}}\n\n";
                    return SseResponse(sse);
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"你好\"}]}],\"usage\":{\"input_tokens\":6,\"output_tokens\":2}}", Encoding.UTF8, "application/json")
                };
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var request = new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" };

            var anthropicConfig = new TranslationProviderConfig
            {
                Id = "a1", Name = "Claude", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.AnthropicMessages, BaseUrl = "https://api.anthropic.com",
                Model = "claude-test", ApiKey = "sk-ant", Streaming = true
            };
            var plain = await service.TranslateAsync(request, anthropicConfig, CancellationToken.None);
            Assert.IsTrue(plain.Success);
            Assert.AreEqual("你好", plain.Text);
            StringAssert.Contains(requests[^1].Url, "https://api.anthropic.com/v1/messages");
            Assert.AreEqual("sk-ant", requests[^1].ApiKey);
            Assert.AreEqual(AiApiFormatAdapter.AnthropicVersion, requests[^1].Version);
            StringAssert.Contains(requests[^1].Body, "\"max_tokens\":");
            StringAssert.Contains(requests[^1].Body, "\"system\":");

            var chunks = new List<string>();
            var streamed = await service.TranslateStreamAsync(request, anthropicConfig,
                text => { chunks.Add(text); return Task.CompletedTask; }, CancellationToken.None);
            Assert.IsTrue(streamed.Success);
            Assert.AreEqual("你好", streamed.Text);
            CollectionAssert.AreEqual(new[] { "你", "你好" }, chunks);

            var responsesConfig = new TranslationProviderConfig
            {
                Id = "r1", Name = "Responses", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.OpenAiResponses, BaseUrl = "https://api.openai.com/v1",
                Model = "gpt-test", ApiKey = "sk-openai", Streaming = true
            };
            var responsesPlain = await service.TranslateAsync(request, responsesConfig, CancellationToken.None);
            Assert.IsTrue(responsesPlain.Success);
            Assert.AreEqual("你好", responsesPlain.Text);
            StringAssert.Contains(requests[^1].Url, "https://api.openai.com/v1/responses");
            StringAssert.Contains(requests[^1].Body, "\"instructions\":");
            StringAssert.Contains(requests[^1].Body, "\"input\":");

            chunks.Clear();
            var responsesStreamed = await service.TranslateStreamAsync(request, responsesConfig,
                text => { chunks.Add(text); return Task.CompletedTask; }, CancellationToken.None);
            Assert.IsTrue(responsesStreamed.Success);
            Assert.AreEqual("你好", responsesStreamed.Text);
            CollectionAssert.AreEqual(new[] { "你", "你好" }, chunks);
        }

        [TestMethod]
        public void ProviderRows_ShowOnlyFieldsRelevantToKindAndFormat()
        {
            var row = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow
            {
                Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.OpenAiChat
            };
            Assert.IsTrue(row.ShowsApiFormat);
            Assert.IsTrue(row.ShowsModel);
            Assert.IsTrue(row.ShowsStreaming);
            Assert.IsTrue(row.ShowsSystemPrompt);
            Assert.IsTrue(row.ShowsApiKey);
            Assert.IsTrue(row.ShowsAccountId);
            Assert.IsFalse(row.ShowsRegion);
            Assert.IsFalse(row.ShowsEmail);
            Assert.IsFalse(row.ShowsSecondarySecret);
            Assert.IsFalse(row.ShowsAppId);
            StringAssert.Contains(row.KindLabel, "OpenAI Chat Completions");

            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.IsTrue(row.ShowsApiFormat);
            Assert.IsFalse(row.ShowsAccountId, "Anthropic format has no {account_id} placeholder");
            StringAssert.Contains(row.KindLabel, "Anthropic Messages");
            row.ApiFormat = AiApiFormat.OpenAiResponses;
            Assert.IsFalse(row.ShowsAccountId);
            StringAssert.Contains(row.KindLabel, "OpenAI Responses");

            row.Kind = TranslationProviderKind.AzureTranslator;
            Assert.IsFalse(row.ShowsApiFormat);
            Assert.IsFalse(row.ShowsModel);
            Assert.IsFalse(row.ShowsStreaming);
            Assert.IsFalse(row.ShowsSystemPrompt);
            Assert.IsTrue(row.ShowsApiKey);
            Assert.IsTrue(row.ShowsRegion);
            Assert.IsFalse(row.ShowsEmail);
            Assert.IsFalse(row.ShowsAccountId);
            Assert.IsFalse(row.ShowsSecondarySecret);
            Assert.AreEqual("Azure Translator", row.KindLabel);

            row.Kind = TranslationProviderKind.MyMemory;
            Assert.IsFalse(row.ShowsApiFormat);
            Assert.IsFalse(row.ShowsModel);
            Assert.IsFalse(row.ShowsStreaming);
            Assert.IsFalse(row.ShowsApiKey, "MyMemory is keyless");
            Assert.IsFalse(row.ShowsRegion);
            Assert.IsTrue(row.ShowsEmail);
            Assert.IsFalse(row.ShowsSystemPrompt);
            Assert.AreEqual("MyMemory", row.KindLabel);
        }

        [TestMethod]
        public void SettingsXaml_BindsFieldVisibilityToProviderRules()
        {
            var directory = new System.IO.DirectoryInfo(System.IO.Path.GetDirectoryName(typeof(AiApiFormatCompatTests).Assembly.Location) ?? AppContext.BaseDirectory);
            string root = null;
            for (var i = 0; i < 10 && directory != null; i++, directory = directory.Parent)
            {
                if (System.IO.File.Exists(System.IO.Path.Combine(directory.FullName, "LibmpvIptvClient.csproj"))) { root = directory.FullName; break; }
            }
            Assert.IsNotNull(root);
            var xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Controls", "RealtimeTranslationSettingsView.xaml"));
            foreach (var prop in new[] { "ShowsApiFormat", "ShowsModel", "ShowsApiKey", "ShowsSecondarySecret", "ShowsStreaming", "ShowsRegion", "ShowsAccountId", "ShowsAppId", "ShowsEmail", "ShowsSystemPrompt", "ShowsExtraHeaders", "ShowsBaseUrlHint", "ShowsSingleBaseUrl" })
                StringAssert.Contains(xaml, $"{{Binding {prop}, Converter={{StaticResource RtBoolToVisibility}}}}");
            StringAssert.Contains(xaml, "RealtimeTranslation_ApiFormatHint");
            StringAssert.Contains(xaml, "IsEnabled=\"{Binding CanChangeKind}\"");
            StringAssert.Contains(xaml, "Text=\"{Binding BaseUrlHint}\"");
            StringAssert.Contains(xaml, "Text=\"{Binding BaseUrlAnthropic, UpdateSourceTrigger=PropertyChanged}\"");
            StringAssert.Contains(xaml, "Text=\"{Binding BaseUrlOpenAI, UpdateSourceTrigger=PropertyChanged}\"");
            StringAssert.Contains(xaml, "IsEnabled=\"{Binding IsBaseUrlEditable}\"");
            var strings = System.IO.File.ReadAllText(System.IO.Path.Combine(root, "Resources", "Strings.zh-CN.xaml"));
            StringAssert.Contains(strings, "RealtimeTranslation_BaseUrlFormatHint");
        }


        [TestMethod]
        public void PresetRow_BindsDualBaseUrlsAndNativeFormatPerModel()
        {
            var preset = TranslationProviderPresets.CreateConfig("deepseek");
            var row = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(preset);
            Assert.IsTrue(row.IsOpenAiCompatible);
            Assert.IsFalse(row.IsCustomProvider);
            Assert.IsFalse(row.CanChangeKind, "preset protocol category stays fixed to LLM");
            Assert.AreEqual("deepseek-flash", row.Model);
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrlOpenAI);
            Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrlAnthropic);

            // Format switches select the matching endpoint field without touching the model.
            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrl);
            Assert.AreEqual("deepseek-flash", row.Model);
            row.ApiFormat = AiApiFormat.OpenAiResponses;
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrl);
            row.ApiFormat = AiApiFormat.OpenAiChat;
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrl);

            // Selecting an Anthropic model switches to Anthropic Messages + Anthropic endpoint.
            row.Model = "claude-sonnet-4-5";
            Assert.AreEqual(AiApiFormat.AnthropicMessages, row.ApiFormat);
            Assert.AreEqual("https://api.anthropic.com", row.BaseUrlAnthropic);
            Assert.AreEqual("https://api.anthropic.com/v1", row.BaseUrlOpenAI);
            Assert.AreEqual("https://api.anthropic.com", row.BaseUrl);

            // Selecting an OpenAI model switches back to an OpenAI format + OpenAI endpoint.
            row.Model = "gpt-5-mini";
            Assert.AreEqual(AiApiFormat.OpenAiChat, row.ApiFormat);
            Assert.AreEqual("https://api.openai.com/v1", row.BaseUrlOpenAI);
            Assert.AreEqual("https://api.anthropic.com", row.BaseUrlAnthropic);
            Assert.AreEqual("https://api.openai.com/v1", row.BaseUrl);

            row.Model = "gemini-3.5-flash-lite";
            Assert.AreEqual("https://generativelanguage.googleapis.com/v1beta/openai", row.BaseUrlOpenAI);
            row.Model = "glm-4.7-flash";
            Assert.AreEqual("https://open.bigmodel.cn/api/paas/v4", row.BaseUrlOpenAI);
            row.Model = "deepseek-chat";
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrlOpenAI);
            Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrlAnthropic);

            // Anthropic preset keeps its native format and Anthropic endpoint.
            var claudeRow = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(
                TranslationProviderPresets.CreateConfig("anthropic-claude"));
            Assert.AreEqual(AiApiFormat.AnthropicMessages, claudeRow.ApiFormat);
            Assert.AreEqual("https://api.anthropic.com", claudeRow.BaseUrlAnthropic);
            Assert.AreEqual("https://api.anthropic.com/v1", claudeRow.BaseUrlOpenAI);
            Assert.AreEqual("https://api.anthropic.com", claudeRow.BaseUrl);

            // OpenAI Responses preset uses the OpenAI endpoint.
            var responsesRow = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(
                TranslationProviderPresets.CreateConfig("openai-responses"));
            Assert.AreEqual(AiApiFormat.OpenAiResponses, responsesRow.ApiFormat);
            Assert.AreEqual("https://api.openai.com/v1", responsesRow.BaseUrlOpenAI);

            // Proxy presets keep their gateway endpoint even for namespaced third-party model ids.
            var proxyRow = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(
                TranslationProviderPresets.CreateConfig("openrouter-free"));
            Assert.AreEqual("https://openrouter.ai/api/v1", proxyRow.BaseUrlOpenAI);
            proxyRow.Model = "anthropic/claude-sonnet-4-5";
            Assert.AreEqual("https://openrouter.ai/api/v1", proxyRow.BaseUrlOpenAI);
        }

        [TestMethod]
        public void PresetAddAndReload_AutoFillsBothEndpointsAndLocksFields()
        {
            var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel();
            var row = vm.AddPreset("deepseek");
            Assert.IsFalse(row.IsBaseUrlEditable, "preset endpoints are linked and read-only");
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrlOpenAI);
            Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrlAnthropic);
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrl);

            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://api.deepseek.com/anthropic", row.BaseUrl);
            row.ApiFormat = AiApiFormat.OpenAiResponses;
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrl);
            row.ApiFormat = AiApiFormat.OpenAiChat;
            Assert.AreEqual("https://api.deepseek.com", row.BaseUrl);

            // A preset whose model has no native Anthropic endpoint still fills the Anthropic field.
            var gemini = vm.AddPreset("gemini-free");
            Assert.IsFalse(gemini.IsBaseUrlEditable);
            Assert.AreEqual("https://generativelanguage.googleapis.com/v1beta/openai", gemini.BaseUrlOpenAI);
            Assert.AreEqual("https://api.anthropic.com", gemini.BaseUrlAnthropic);

            // Saved preset config reloads both endpoints; switching format still links automatically.
            var saved = vm.BuildSaveConfig();
            var reloaded = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel();
            reloaded.LoadFrom(saved);
            var deepseek = reloaded.Providers.First(p => p.PresetId == "deepseek");
            reloaded.SelectedProvider = deepseek;
            Assert.IsFalse(deepseek.IsBaseUrlEditable);
            Assert.AreEqual("https://api.deepseek.com", deepseek.BaseUrlOpenAI);
            Assert.AreEqual("https://api.deepseek.com/anthropic", deepseek.BaseUrlAnthropic);
            deepseek.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://api.deepseek.com/anthropic", deepseek.BaseUrl);
            deepseek.ApiFormat = AiApiFormat.OpenAiResponses;
            Assert.AreEqual("https://api.deepseek.com", deepseek.BaseUrl);
        }

        [TestMethod]
        public void CustomRow_UsesSeparateUserEnteredBaseUrlsPerFormat()
        {
            var custom = TranslationProviderPresets.CreateConfig(TranslationProviderPresets.CustomOpenAiPresetId);
            var row = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(custom);
            Assert.IsTrue(row.IsCustomProvider);
            Assert.IsTrue(row.IsBaseUrlEditable, "custom endpoints are entered by the user");
            Assert.IsFalse(row.CanChangeKind, "custom provider protocol category is also fixed to LLM");
            Assert.AreEqual(TranslationProviderKind.OpenAiCompatible, row.Kind);
            Assert.AreEqual("", row.BaseUrlAnthropic);
            Assert.AreEqual("", row.BaseUrlOpenAI);
            Assert.IsTrue(row.ShowsBaseUrlHint);
            StringAssert.Contains(row.BaseUrlHint, "https://api.openai.com/v1");

            row.BaseUrlAnthropic = "https://my-gateway.example/anthropic";
            row.BaseUrlOpenAI = "https://my-gateway.example/v1";
            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://my-gateway.example/anthropic", row.BaseUrl);
            StringAssert.Contains(row.BaseUrlHint, "https://api.anthropic.com");
            Assert.AreEqual("", row.Model, "format switch must not replace the selected model");

            row.ApiFormat = AiApiFormat.OpenAiResponses;
            Assert.AreEqual("https://my-gateway.example/v1", row.BaseUrl);
            StringAssert.Contains(row.BaseUrlHint, "https://api.openai.com/v1");
            row.Model = "claude-sonnet-4-5";
            Assert.AreEqual("https://my-gateway.example/v1", row.BaseUrl, "custom provider URLs stay user-entered");
            Assert.AreEqual("https://my-gateway.example/anthropic", row.BaseUrlAnthropic);
        }

        [TestMethod]
        public void LegacyRowWithoutPreset_KeepsProtocolLinkage()
        {
            var row = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow
            {
                Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.OpenAiChat,
                BaseUrl = "https://api.openai.com/v1"
            };
            Assert.IsTrue(row.CanChangeKind);

            row.ApiFormat = AiApiFormat.AnthropicMessages;
            Assert.AreEqual("https://api.anthropic.com", row.BaseUrl);

            row.Kind = TranslationProviderKind.AzureTranslator;
            Assert.AreEqual("https://api.cognitive.microsofttranslator.com", row.BaseUrl);
            Assert.AreEqual(AiApiFormat.OpenAiChat, row.ApiFormat);
            Assert.AreEqual("", row.Model);
            Assert.IsTrue(row.ShowsRegion);

            row.Kind = TranslationProviderKind.MyMemory;
            Assert.AreEqual("https://api.mymemory.translated.net/get", row.BaseUrl);
            Assert.IsFalse(row.ShowsApiKey);
        }

        [TestMethod]
        public void InvalidProtocolFormatCombination_NormalizesToChat()
        {
            var cfg = new RealtimeTranslationConfig
            {
                Providers = new List<TranslationProviderConfig>
                {
                    new() { Id = "az", Kind = TranslationProviderKind.AzureTranslator, ApiFormat = AiApiFormat.AnthropicMessages, BaseUrl = "https://api.cognitive.microsofttranslator.com" },
                    new() { Id = "mm", Kind = TranslationProviderKind.MyMemory, ApiFormat = AiApiFormat.OpenAiResponses, BaseUrl = "https://api.mymemory.translated.net/get" }
                }
            };
            cfg.Normalize();
            Assert.AreEqual(AiApiFormat.OpenAiChat, cfg.Providers[0].ApiFormat);
            Assert.AreEqual(AiApiFormat.OpenAiChat, cfg.Providers[1].ApiFormat);

            var row = LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow.FromConfig(cfg.Providers[0]);
            Assert.AreEqual(AiApiFormat.OpenAiChat, row.ApiFormat);
        }

        [TestMethod]
        public void ProviderRow_FormatSwitchResetsCachedModelList()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srcbox-link-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(dir);
            try
            {
                var cache = new TranslationModelCacheStore(System.IO.Path.Combine(dir, TranslationModelCacheStore.FileName));
                var row = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.TranslationProviderRow
                {
                    Id = "p1", Kind = TranslationProviderKind.OpenAiCompatible, ApiFormat = AiApiFormat.OpenAiChat,
                    BaseUrl = "https://api.openai.com/v1"
                };
                cache.Set(TranslationModelCacheStore.BuildKey(row.Id, row.BaseUrl, row.ApiFormat, row.Kind), new[] { "gpt-5-mini" });
                var cfg = new RealtimeTranslationConfig { Providers = new List<TranslationProviderConfig> { row.BuildConfig() } };
                cfg.Normalize();
                var vm = new LibmpvIptvClient.Architecture.Presentation.Mvvm.Settings.SettingsRealtimeTranslationViewModel(null, cache);
                vm.LoadFrom(cfg);
                CollectionAssert.AreEqual(new[] { "gpt-5-mini" }, vm.Models.ToList());

                // Switching format clears the old endpoint's list; the new endpoint has no cache yet.
                vm.SelectedProvider!.ApiFormat = AiApiFormat.AnthropicMessages;
                Assert.AreEqual(0, vm.Models.Count);
                Assert.AreEqual("https://api.anthropic.com", vm.SelectedProvider.BaseUrl);
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }
        }


        [TestMethod]
        public async Task Service_AnthropicDeepSeek_RoutesToMessagesEndpointAndFallsBackModelList()
        {
            var requests = new List<(string Method, string Url, string Auth, string ApiKey, string Body)>();
            var http = new HttpClient(new StubHandler(request =>
            {
                var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? "";
                var url = request.RequestUri!.ToString();
                var auth = request.Headers.Authorization?.ToString() ?? "";
                var key = request.Headers.TryGetValues("x-api-key", out var keys) ? string.Join("", keys) : "";
                requests.Add((request.Method.Method, url, auth, key, body));
                if (url.EndsWith("/anthropic/v1/messages", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"你好\"}],\"stop_reason\":\"end_turn\",\"usage\":{\"input_tokens\":3,\"output_tokens\":2}}", Encoding.UTF8, "application/json")
                    };
                }
                if (url.Contains("/anthropic/v1/models", StringComparison.OrdinalIgnoreCase))
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":{\"message\":\"Model or endpoint not found\"}}", Encoding.UTF8, "application/json") };
                if (url.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"object\":\"list\",\"data\":[{\"id\":\"deepseek-flash\"},{\"id\":\"deepseek-v4-pro\"}]}", Encoding.UTF8, "application/json")
                    };
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var service = new OpenAiCompatibleTranslationService(http);
            var config = new TranslationProviderConfig
            {
                Id = "ds1", Name = "DeepSeek", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.AnthropicMessages,
                BaseUrlAnthropic = "https://api.deepseek.com/anthropic",
                BaseUrlOpenAI = "https://api.deepseek.com",
                BaseUrl = "https://api.deepseek.com/anthropic",
                Model = "deepseek-flash", ApiKey = "sk-test"
            };

            var result = await service.TranslateAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, CancellationToken.None);
            Assert.IsTrue(result.Success, result.ErrorMessage);
            Assert.AreEqual("你好", result.Text);
            var call = requests[^1];
            Assert.AreEqual("POST", call.Method);
            Assert.AreEqual("https://api.deepseek.com/anthropic/v1/messages", call.Url);
            Assert.AreEqual("sk-test", call.ApiKey);
            StringAssert.Contains(call.Body, "\"system\":");
            StringAssert.Contains(call.Body, "\"max_tokens\":");
            StringAssert.Contains(call.Body, "\"messages\":");

            var models = await service.ListModelsAsync(config, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "deepseek-flash", "deepseek-v4-pro" }, models.ToList());
            Assert.IsTrue(requests.Any(r => r.Url == "https://api.deepseek.com/anthropic/v1/models"));
            var fallback = requests.Last(r => r.Url == "https://api.deepseek.com/models");
            Assert.AreEqual("Bearer sk-test", fallback.Auth);
        }

        [TestMethod]
        public async Task Service_AnthropicStream_IncompleteOrBareErrorFails()
        {
            var incomplete = new HttpClient(new StubHandler(_ => SseResponse(
                "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"delta\":{\"type\":\"text_delta\",\"text\":\"你\"}}\n\n")));
            var service = new OpenAiCompatibleTranslationService(incomplete);
            var config = new TranslationProviderConfig
            {
                Id = "a1", Name = "Claude", Kind = TranslationProviderKind.OpenAiCompatible,
                ApiFormat = AiApiFormat.AnthropicMessages, BaseUrlAnthropic = "https://api.anthropic.com",
                Model = "claude-test", ApiKey = "sk-ant", Streaming = true
            };
            var result = await service.TranslateStreamAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, text => Task.CompletedTask, CancellationToken.None);
            Assert.IsFalse(result.Success, "stream without message_stop must be treated as incomplete");
            StringAssert.Contains(result.ErrorMessage, "completion");

            var bareError = new HttpClient(new StubHandler(_ => SseResponse(
                "data: {\"error\":{\"message\":\"overloaded\"}}\n\n")));
            var service2 = new OpenAiCompatibleTranslationService(bareError);
            var result2 = await service2.TranslateStreamAsync(
                new TranslationRequest { Text = "hello", SourceLanguage = "en", TargetLanguage = "zh-Hans" },
                config, text => Task.CompletedTask, CancellationToken.None);
            Assert.IsFalse(result2.Success);
            StringAssert.Contains(result2.ErrorMessage, "overloaded");
        }

    }
}
