using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LibmpvIptvClient.Services.Translation
{
    /// <summary>Wire format of an AI HTTP endpoint. All formats share one canonical request/response model.</summary>
    public enum AiApiFormat
    {
        OpenAiChat = 0,
        AnthropicMessages = 1,
        OpenAiResponses = 2
    }

    public sealed class AiMessage
    {
        /// <summary>system / user / assistant / tool</summary>
        public string Role { get; set; } = "user";
        public string Content { get; set; } = "";
        public string ToolCallId { get; set; } = "";
        public string Name { get; set; } = "";
        public List<AiToolCall> ToolCalls { get; set; } = new();
    }

    public sealed class AiToolCall
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>JSON object text with the tool arguments.</summary>
        public string ArgumentsJson { get; set; } = "{}";
    }

    public sealed class AiToolDefinition
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        /// <summary>JSON schema text of the tool input parameters.</summary>
        public string ParametersJson { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
    }

    /// <summary>Format-neutral chat request: adapters serialize it into each provider wire format.</summary>
    public sealed class AiChatRequest
    {
        public string Model { get; set; } = "";
        public string System { get; set; } = "";
        public List<AiMessage> Messages { get; set; } = new();
        public List<AiToolDefinition> Tools { get; set; } = new();
        /// <summary>auto / none / required / tool:&lt;name&gt;</summary>
        public string ToolChoice { get; set; } = "";
        public int? MaxTokens { get; set; }
        public double? Temperature { get; set; }
        public List<string> StopSequences { get; set; } = new();
        public bool Stream { get; set; }
    }

    public sealed class AiChatResponse
    {
        public string Id { get; set; } = "";
        public string Model { get; set; } = "";
        public string Text { get; set; } = "";
        public List<AiToolCall> ToolCalls { get; set; } = new();
        /// <summary>stop / length / tool_calls / content_filter / unknown</summary>
        public string FinishReason { get; set; } = "";
        public int InputTokens { get; set; }
        public int OutputTokens { get; set; }
    }

    public sealed class AiStreamChunk
    {
        public string DeltaText { get; set; } = "";
        public string ToolCallId { get; set; } = "";
        public string ToolCallName { get; set; } = "";
        public string ToolArgumentsDelta { get; set; } = "";
        public string FinishReason { get; set; } = "";
        public int? InputTokens { get; set; }
        public int? OutputTokens { get; set; }
        public string ErrorMessage { get; set; } = "";
        public bool Done { get; set; }
    }

    /// <summary>
    /// Compatibility layer converting the canonical chat model to/from OpenAI Chat Completions,
    /// Anthropic Messages and OpenAI Responses wire formats. Keeps semantics identical across
    /// formats: system prompt, message roles, tool definitions/calls, sampling limits, usage and
    /// streaming deltas map to the closest native field; unknown extra fields are ignored.
    /// </summary>
    public static class AiApiFormatAdapter
    {
        public const string AnthropicVersion = "2023-06-01";
        public const int AnthropicDefaultMaxTokens = 1024;

        public static AiApiFormat Normalize(AiApiFormat format)
            => format is AiApiFormat.AnthropicMessages or AiApiFormat.OpenAiResponses ? format : AiApiFormat.OpenAiChat;

        /// <summary>Builds the chat/completions, messages or responses endpoint URL for a base URL.</summary>
        public static string BuildEndpoint(string baseUrl, AiApiFormat format)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages" })
            {
                if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(0, trimmed.Length - suffix.Length);
                    break;
                }
            }
            format = Normalize(format);
            if (format == AiApiFormat.OpenAiChat) return trimmed + "/chat/completions";
            if (!trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                && !trimmed.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase)
                && !trimmed.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            {
                trimmed += "/v1";
            }
            return format == AiApiFormat.AnthropicMessages ? trimmed + "/messages" : trimmed + "/responses";
        }

        public static string BuildModelsEndpoint(string baseUrl, AiApiFormat format)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages", "/models" })
            {
                if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(0, trimmed.Length - suffix.Length);
                    break;
                }
            }
            format = Normalize(format);
            if (format != AiApiFormat.OpenAiChat
                && !trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)
                && !trimmed.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase)
                && !trimmed.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            {
                trimmed += "/v1";
            }
            return trimmed + "/models";
        }

        public static void ApplyAuthHeaders(HttpRequestMessage request, AiApiFormat format, string? apiKey)
        {
            var key = (apiKey ?? "").Trim();
            if (key.Length == 0) return;
            if (Normalize(format) == AiApiFormat.AnthropicMessages)
            {
                if (!request.Headers.Contains("x-api-key")) request.Headers.TryAddWithoutValidation("x-api-key", key);
                if (!request.Headers.Contains("anthropic-version")) request.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
            }
            else
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
        }

        // ---------------- Request serialization ----------------

        public static string BuildRequestBody(AiApiFormat format, AiChatRequest request)
        {
            var node = Normalize(format) switch
            {
                AiApiFormat.AnthropicMessages => BuildAnthropicRequest(request),
                AiApiFormat.OpenAiResponses => BuildResponsesRequest(request),
                _ => BuildOpenAiChatRequest(request)
            };
            return node.ToJsonString();
        }

        private static JsonObject BuildOpenAiChatRequest(AiChatRequest request)
        {
            var messages = new JsonArray();
            var system = request.System ?? "";
            foreach (var msg in request.Messages ?? new List<AiMessage>())
            {
                if (string.Equals(msg.Role, "system", StringComparison.OrdinalIgnoreCase))
                {
                    if (system.Length > 0) system += "\n";
                    system += msg.Content ?? "";
                }
            }
            if (system.Length > 0)
                messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });

            foreach (var msg in request.Messages ?? new List<AiMessage>())
            {
                var role = (msg.Role ?? "user").ToLowerInvariant();
                if (role == "system") continue;
                var item = new JsonObject { ["role"] = role };
                if (role == "tool")
                {
                    item["tool_call_id"] = msg.ToolCallId ?? "";
                    item["content"] = msg.Content ?? "";
                }
                else if (role == "assistant" && msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                {
                    if (!string.IsNullOrEmpty(msg.Content)) item["content"] = msg.Content;
                    var calls = new JsonArray();
                    foreach (var call in msg.ToolCalls)
                    {
                        calls.Add(new JsonObject
                        {
                            ["id"] = call.Id ?? "",
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = call.Name ?? "",
                                ["arguments"] = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson
                            }
                        });
                    }
                    item["tool_calls"] = calls;
                }
                else
                {
                    item["content"] = msg.Content ?? "";
                    if (!string.IsNullOrEmpty(msg.Name)) item["name"] = msg.Name;
                }
                messages.Add(item);
            }

            var body = new JsonObject
            {
                ["model"] = request.Model ?? "",
                ["messages"] = messages,
                ["stream"] = request.Stream
            };
            if (request.MaxTokens.HasValue) body["max_tokens"] = request.MaxTokens.Value;
            if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
            if (request.StopSequences != null && request.StopSequences.Count > 0)
                body["stop"] = ToJsonArray(request.StopSequences);
            if (request.Tools != null && request.Tools.Count > 0)
            {
                var tools = new JsonArray();
                foreach (var tool in request.Tools)
                {
                    tools.Add(new JsonObject
                    {
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = tool.Name ?? "",
                            ["description"] = tool.Description ?? "",
                            ["parameters"] = ParseJsonOrEmptyObject(tool.ParametersJson)
                        }
                    });
                }
                body["tools"] = tools;
                if (!string.IsNullOrWhiteSpace(request.ToolChoice)) body["tool_choice"] = BuildOpenAiToolChoice(request.ToolChoice);
            }
            return body;
        }

        private static JsonNode BuildOpenAiToolChoice(string choice)
        {
            var value = (choice ?? "").Trim();
            if (value.StartsWith("tool:", StringComparison.OrdinalIgnoreCase))
            {
                return new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = value.Substring(5).Trim() }
                };
            }
            return JsonValue.Create(value.ToLowerInvariant())!;
        }

        private static JsonObject BuildAnthropicRequest(AiChatRequest request)
        {
            var system = request.System ?? "";
            var messages = new JsonArray();
            foreach (var msg in request.Messages ?? new List<AiMessage>())
            {
                var role = (msg.Role ?? "user").ToLowerInvariant();
                if (role == "system")
                {
                    if (system.Length > 0) system += "\n";
                    system += msg.Content ?? "";
                    continue;
                }
                if (role == "tool")
                {
                    var block = new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = msg.ToolCallId ?? "",
                        ["content"] = msg.Content ?? ""
                    };
                    AppendAnthropicMessage(messages, "user", new JsonArray { block });
                    continue;
                }
                if (role == "assistant" && msg.ToolCalls != null && msg.ToolCalls.Count > 0)
                {
                    var blocks = new JsonArray();
                    if (!string.IsNullOrEmpty(msg.Content))
                        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = msg.Content });
                    foreach (var call in msg.ToolCalls)
                    {
                        blocks.Add(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["id"] = call.Id ?? "",
                            ["name"] = call.Name ?? "",
                            ["input"] = ParseJsonOrEmptyObject(call.ArgumentsJson)
                        });
                    }
                    AppendAnthropicMessage(messages, "assistant", blocks);
                    continue;
                }
                AppendAnthropicMessage(messages, role == "assistant" ? "assistant" : "user", msg.Content ?? "");
            }

            var body = new JsonObject
            {
                ["model"] = request.Model ?? "",
                ["max_tokens"] = request.MaxTokens ?? AnthropicDefaultMaxTokens,
                ["messages"] = messages,
                ["stream"] = request.Stream
            };
            if (!string.IsNullOrWhiteSpace(system)) body["system"] = system;
            if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
            if (request.StopSequences != null && request.StopSequences.Count > 0)
                body["stop_sequences"] = ToJsonArray(request.StopSequences);
            if (request.Tools != null && request.Tools.Count > 0)
            {
                var tools = new JsonArray();
                foreach (var tool in request.Tools)
                {
                    tools.Add(new JsonObject
                    {
                        ["name"] = tool.Name ?? "",
                        ["description"] = tool.Description ?? "",
                        ["input_schema"] = ParseJsonOrEmptyObject(tool.ParametersJson)
                    });
                }
                body["tools"] = tools;
                if (!string.IsNullOrWhiteSpace(request.ToolChoice))
                {
                    var choice = request.ToolChoice.Trim();
                    if (choice.StartsWith("tool:", StringComparison.OrdinalIgnoreCase))
                        body["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = choice.Substring(5).Trim() };
                    else
                        body["tool_choice"] = new JsonObject { ["type"] = choice.Equals("required", StringComparison.OrdinalIgnoreCase) ? "any" : choice.Equals("none", StringComparison.OrdinalIgnoreCase) ? "none" : "auto" };
                }
            }
            return body;
        }

        private static void AppendAnthropicMessage(JsonArray messages, string role, JsonNode content)
        {
            // Anthropic requires alternating roles; merge consecutive blocks of the same role.
            if (messages.Count > 0 && messages[messages.Count - 1] is JsonObject last
                && string.Equals(last["role"]?.GetValue<string>(), role, StringComparison.Ordinal))
            {
                var existing = last["content"] as JsonArray ?? new JsonArray(last["content"]?.DeepClone() ?? JsonValue.Create(""));
                if (content is JsonArray incoming)
                {
                    foreach (var block in incoming) existing.Add(block?.DeepClone());
                }
                else
                {
                    existing.Add(new JsonObject { ["type"] = "text", ["text"] = content?.GetValue<string>() ?? "" });
                }
                last["content"] = existing;
                return;
            }
            messages.Add(new JsonObject { ["role"] = role, ["content"] = content.DeepClone() });
        }

        private static JsonObject BuildResponsesRequest(AiChatRequest request)
        {
            var system = request.System ?? "";
            var input = new JsonArray();
            foreach (var msg in request.Messages ?? new List<AiMessage>())
            {
                var role = (msg.Role ?? "user").ToLowerInvariant();
                if (role == "system")
                {
                    if (system.Length > 0) system += "\n";
                    system += msg.Content ?? "";
                    continue;
                }
                if (role == "tool")
                {
                    input.Add(new JsonObject
                    {
                        ["type"] = "function_call_output",
                        ["call_id"] = msg.ToolCallId ?? "",
                        ["output"] = msg.Content ?? ""
                    });
                    continue;
                }
                if (role == "assistant")
                {
                    if (!string.IsNullOrEmpty(msg.Content))
                    {
                        input.Add(new JsonObject
                        {
                            ["role"] = "assistant",
                            ["content"] = new JsonArray { new JsonObject { ["type"] = "output_text", ["text"] = msg.Content } }
                        });
                    }
                    if (msg.ToolCalls != null)
                    {
                        foreach (var call in msg.ToolCalls)
                        {
                            input.Add(new JsonObject
                            {
                                ["type"] = "function_call",
                                ["call_id"] = call.Id ?? "",
                                ["name"] = call.Name ?? "",
                                ["arguments"] = string.IsNullOrWhiteSpace(call.ArgumentsJson) ? "{}" : call.ArgumentsJson
                            });
                        }
                    }
                    continue;
                }
                input.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray { new JsonObject { ["type"] = "input_text", ["text"] = msg.Content ?? "" } }
                });
            }

            var body = new JsonObject
            {
                ["model"] = request.Model ?? "",
                ["input"] = input,
                ["stream"] = request.Stream
            };
            if (!string.IsNullOrWhiteSpace(system)) body["instructions"] = system;
            if (request.MaxTokens.HasValue) body["max_output_tokens"] = request.MaxTokens.Value;
            if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
            if (request.Tools != null && request.Tools.Count > 0)
            {
                var tools = new JsonArray();
                foreach (var tool in request.Tools)
                {
                    tools.Add(new JsonObject
                    {
                        ["type"] = "function",
                        ["name"] = tool.Name ?? "",
                        ["description"] = tool.Description ?? "",
                        ["parameters"] = ParseJsonOrEmptyObject(tool.ParametersJson)
                    });
                }
                body["tools"] = tools;
                if (!string.IsNullOrWhiteSpace(request.ToolChoice))
                {
                    var choice = request.ToolChoice.Trim();
                    if (choice.StartsWith("tool:", StringComparison.OrdinalIgnoreCase))
                        body["tool_choice"] = new JsonObject { ["type"] = "function", ["name"] = choice.Substring(5).Trim() };
                    else
                        body["tool_choice"] = JsonValue.Create(choice.ToLowerInvariant())!;
                }
            }
            return body;
        }

        // ---------------- Response parsing ----------------

        public static AiChatResponse ParseResponse(AiApiFormat format, string body)
        {
            format = Normalize(format);
            var result = new AiChatResponse();
            if (string.IsNullOrWhiteSpace(body)) return result;
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return result;
            result.Id = ReadString(root, "id");
            result.Model = ReadString(root, "model");

            if (format == AiApiFormat.AnthropicMessages)
            {
                if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    var text = new StringBuilder();
                    foreach (var block in content.EnumerateArray())
                    {
                        var type = ReadString(block, "type");
                        if (type == "text") text.Append(ReadString(block, "text"));
                        else if (type == "tool_use")
                        {
                            result.ToolCalls.Add(new AiToolCall
                            {
                                Id = ReadString(block, "id"),
                                Name = ReadString(block, "name"),
                                ArgumentsJson = block.TryGetProperty("input", out var input) ? input.GetRawText() : "{}"
                            });
                        }
                    }
                    result.Text = text.ToString();
                }
                result.FinishReason = MapAnthropicStopReason(ReadString(root, "stop_reason"));
                ReadAnthropicUsage(root, result);
                return result;
            }

            if (format == AiApiFormat.OpenAiResponses)
            {
                if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String)
                    result.Text = ot.GetString() ?? "";
                if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                {
                    var text = new StringBuilder();
                    foreach (var item in output.EnumerateArray())
                    {
                        var type = ReadString(item, "type");
                        if (type == "message" && item.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var part in parts.EnumerateArray())
                            {
                                var partType = ReadString(part, "type");
                                if (partType is "output_text" or "text") text.Append(ReadString(part, "text"));
                            }
                        }
                        else if (type == "function_call")
                        {
                            result.ToolCalls.Add(new AiToolCall
                            {
                                Id = ReadString(item, "call_id").Length > 0 ? ReadString(item, "call_id") : ReadString(item, "id"),
                                Name = ReadString(item, "name"),
                                ArgumentsJson = ReadString(item, "arguments")
                            });
                        }
                    }
                    if (text.Length > 0) result.Text = text.ToString();
                }
                var status = ReadString(root, "status");
                var incomplete = "";
                if (root.TryGetProperty("incomplete_details", out var inc) && inc.ValueKind == JsonValueKind.Object)
                    incomplete = ReadString(inc, "reason");
                result.FinishReason = status switch
                {
                    "incomplete" when incomplete == "max_output_tokens" => "length",
                    "incomplete" when incomplete == "content_filter" => "content_filter",
                    _ => result.ToolCalls.Count > 0 ? "tool_calls" : "stop"
                };
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    result.InputTokens = ReadInt(usage, "input_tokens");
                    result.OutputTokens = ReadInt(usage, "output_tokens");
                }
                return result;
            }

            // OpenAI Chat Completions
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
                {
                    if (message.TryGetProperty("content", out var content))
                    {
                        if (content.ValueKind == JsonValueKind.String) result.Text = content.GetString() ?? "";
                        else if (content.ValueKind == JsonValueKind.Array)
                        {
                            var text = new StringBuilder();
                            foreach (var part in content.EnumerateArray())
                            {
                                if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                                    text.Append(t.GetString());
                            }
                            result.Text = text.ToString();
                        }
                    }
                    if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var call in calls.EnumerateArray())
                        {
                            var fn = call.TryGetProperty("function", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
                            result.ToolCalls.Add(new AiToolCall
                            {
                                Id = ReadString(call, "id"),
                                Name = fn.ValueKind == JsonValueKind.Object ? ReadString(fn, "name") : "",
                                ArgumentsJson = fn.ValueKind == JsonValueKind.Object ? ReadString(fn, "arguments") : "{}"
                            });
                        }
                    }
                }
                result.FinishReason = ReadString(choice, "finish_reason");
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    result.InputTokens = ReadInt(usage, "prompt_tokens");
                    result.OutputTokens = ReadInt(usage, "completion_tokens");
                }
            }
            return result;
        }

        // ---------------- Streaming chunk parsing ----------------

        /// <summary>Parses one SSE data payload for the given format; returns null for ignored events.</summary>
        public static AiStreamChunk? ParseStreamData(AiApiFormat format, string data)
        {
            if (string.IsNullOrWhiteSpace(data)) return null;
            if (data.Trim() == "[DONE]") return new AiStreamChunk { Done = true };
            JsonDocument doc;
            try { doc = JsonDocument.Parse(data); }
            catch { return null; }
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return null;
                format = Normalize(format);
                // DeepSeek/Anthropic may send an unnamed data frame carrying {"error":{...}}
                // before closing the connection (no SSE event name or top-level type).
                if (!root.TryGetProperty("type", out _) && root.TryGetProperty("error", out var bareError)
                    && bareError.ValueKind == JsonValueKind.Object)
                {
                    return new AiStreamChunk
                    {
                        ErrorMessage = ReadString(bareError, "message") is { Length: > 0 } msg ? msg : "Stream error",
                        Done = true
                    };
                }
                if (format == AiApiFormat.AnthropicMessages) return ParseAnthropicStream(root);
                if (format == AiApiFormat.OpenAiResponses) return ParseResponsesStream(root);
                return ParseOpenAiChatStream(root);
            }
        }

        private static AiStreamChunk? ParseOpenAiChatStream(JsonElement root)
        {
            var chunk = new AiStreamChunk();
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                chunk.InputTokens = ReadInt(usage, "prompt_tokens");
                chunk.OutputTokens = ReadInt(usage, "completion_tokens");
            }
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return chunk.InputTokens.HasValue || chunk.OutputTokens.HasValue ? chunk : null;
            var choice = choices[0];
            if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    chunk.DeltaText = content.GetString() ?? "";
                if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() > 0)
                {
                    var call = calls[0];
                    chunk.ToolCallId = ReadString(call, "id");
                    if (call.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                    {
                        chunk.ToolCallName = ReadString(fn, "name");
                        chunk.ToolArgumentsDelta = ReadString(fn, "arguments");
                    }
                }
            }
            chunk.FinishReason = ReadString(choice, "finish_reason");
            if (string.IsNullOrEmpty(chunk.DeltaText) && string.IsNullOrEmpty(chunk.ToolArgumentsDelta)
                && string.IsNullOrEmpty(chunk.ToolCallName) && string.IsNullOrEmpty(chunk.FinishReason)
                && !chunk.InputTokens.HasValue && !chunk.OutputTokens.HasValue)
                return null;
            return chunk;
        }

        private static AiStreamChunk? ParseAnthropicStream(JsonElement root)
        {
            var type = ReadString(root, "type");
            var chunk = new AiStreamChunk();
            switch (type)
            {
                case "message_start":
                    if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
                        && message.TryGetProperty("usage", out var startUsage) && startUsage.ValueKind == JsonValueKind.Object)
                        chunk.InputTokens = ReadInt(startUsage, "input_tokens");
                    break;
                case "content_block_start":
                    if (root.TryGetProperty("content_block", out var block) && block.ValueKind == JsonValueKind.Object
                        && ReadString(block, "type") == "tool_use")
                    {
                        chunk.ToolCallId = ReadString(block, "id");
                        chunk.ToolCallName = ReadString(block, "name");
                        if (block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object && input.EnumerateObject().Any())
                            chunk.ToolArgumentsDelta = input.GetRawText();
                    }
                    break;
                case "content_block_delta":
                    if (root.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                    {
                        var deltaType = ReadString(delta, "type");
                        if (deltaType == "text_delta") chunk.DeltaText = ReadString(delta, "text");
                        else if (deltaType == "input_json_delta") chunk.ToolArgumentsDelta = ReadString(delta, "partial_json");
                    }
                    break;
                case "message_delta":
                    if (root.TryGetProperty("delta", out var md) && md.ValueKind == JsonValueKind.Object)
                        chunk.FinishReason = MapAnthropicStopReason(ReadString(md, "stop_reason"));
                    if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                        chunk.OutputTokens = ReadInt(usage, "output_tokens");
                    break;
                case "message_stop":
                    chunk.Done = true;
                    break;
                case "error":
                    chunk.ErrorMessage = root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object
                        ? ReadString(err, "message")
                        : "Anthropic stream error";
                    chunk.Done = true;
                    break;
                case "ping":
                default:
                    return null;
            }
            if (string.IsNullOrEmpty(chunk.DeltaText) && string.IsNullOrEmpty(chunk.ToolArgumentsDelta)
                && string.IsNullOrEmpty(chunk.ToolCallName) && string.IsNullOrEmpty(chunk.FinishReason)
                && string.IsNullOrEmpty(chunk.ErrorMessage)
                && !chunk.InputTokens.HasValue && !chunk.OutputTokens.HasValue && !chunk.Done)
                return null;
            return chunk;
        }

        private static AiStreamChunk? ParseResponsesStream(JsonElement root)
        {
            var type = ReadString(root, "type");
            var chunk = new AiStreamChunk();
            switch (type)
            {
                case "response.output_text.delta":
                    chunk.DeltaText = ReadString(root, "delta");
                    break;
                case "response.output_item.added":
                    if (root.TryGetProperty("item", out var added) && added.ValueKind == JsonValueKind.Object
                        && ReadString(added, "type") == "function_call")
                    {
                        chunk.ToolCallId = ReadString(added, "call_id").Length > 0 ? ReadString(added, "call_id") : ReadString(added, "id");
                        chunk.ToolCallName = ReadString(added, "name");
                        chunk.ToolArgumentsDelta = ReadString(added, "arguments");
                    }
                    break;
                case "response.function_call_arguments.delta":
                    chunk.ToolArgumentsDelta = ReadString(root, "delta");
                    break;
                case "response.output_item.done":
                    if (root.TryGetProperty("item", out var done) && done.ValueKind == JsonValueKind.Object
                        && ReadString(done, "type") == "function_call")
                    {
                        chunk.ToolCallId = ReadString(done, "call_id").Length > 0 ? ReadString(done, "call_id") : ReadString(done, "id");
                        chunk.ToolCallName = ReadString(done, "name");
                    }
                    break;
                case "response.completed":
                case "response.incomplete":
                    if (root.TryGetProperty("response", out var response) && response.ValueKind == JsonValueKind.Object)
                    {
                        if (response.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                        {
                            chunk.InputTokens = ReadInt(usage, "input_tokens");
                            chunk.OutputTokens = ReadInt(usage, "output_tokens");
                        }
                    }
                    chunk.Done = true;
                    break;
                case "response.failed":
                case "error":
                    chunk.ErrorMessage = root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object
                        ? ReadString(err, "message")
                        : (root.TryGetProperty("message", out var msg) ? ReadString(msg, "message") : "Responses stream error");
                    chunk.Done = true;
                    break;
                case "response.created":
                case "response.in_progress":
                case "response.output_text.done":
                case "response.content_part.added":
                case "response.content_part.done":
                    return null;
                default:
                    return null;
            }
            if (string.IsNullOrEmpty(chunk.DeltaText) && string.IsNullOrEmpty(chunk.ToolArgumentsDelta)
                && string.IsNullOrEmpty(chunk.ToolCallName) && string.IsNullOrEmpty(chunk.ErrorMessage)
                && !chunk.InputTokens.HasValue && !chunk.OutputTokens.HasValue && !chunk.Done)
                return null;
            return chunk;
        }

        private static string MapAnthropicStopReason(string reason) => reason switch
        {
            "end_turn" or "stop_sequence" or "pause_turn" => "stop",
            "max_tokens" => "length",
            "tool_use" => "tool_calls",
            "refusal" => "content_filter",
            _ => reason ?? ""
        };

        private static void ReadAnthropicUsage(JsonElement root, AiChatResponse result)
        {
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                result.InputTokens = ReadInt(usage, "input_tokens");
                result.OutputTokens = ReadInt(usage, "output_tokens");
            }
        }

        private static JsonNode ParseJsonOrEmptyObject(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
            try
            {
                var node = JsonNode.Parse(json);
                return node ?? new JsonObject();
            }
            catch
            {
                return new JsonObject();
            }
        }

        private static JsonArray ToJsonArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values) array.Add(value);
            return array;
        }

        private static string ReadString(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object) return "";
            if (!obj.TryGetProperty(name, out var el)) return "";
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString() ?? "",
                JsonValueKind.Number => el.GetRawText(),
                _ => ""
            };
        }

        private static int ReadInt(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object) return 0;
            if (!obj.TryGetProperty(name, out var el)) return 0;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var value)) return value;
            return 0;
        }
    }
}
