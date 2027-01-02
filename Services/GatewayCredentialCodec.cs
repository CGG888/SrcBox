using System;
using System.Security.Cryptography;
using System.Text;

namespace LibmpvIptvClient.Services
{
    public enum GatewaySecretState
    {
        Missing,
        Invalid,
        Valid
    }

    /// <summary>Result of reading a saved gateway credential; never logged or serialized.</summary>
    public sealed class GatewaySecretRead
    {
        public GatewaySecretState State { get; init; }
        public string? Token { get; init; }
        public override string ToString() => State.ToString();
    }

    /// <summary>
    /// Versioned DPAPI envelope. Unlike the legacy CryptoUtil, decryption failures are
    /// distinguishable so a damaged/foreign-user secret is never mistaken for "no token".
    /// </summary>
    public static class GatewayCredentialCodec
    {
        private const string Prefix = "sb-gw-v1:";
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SrcBox.GatewayDiscovery.v1");

        public static string Protect(string token)
        {
            if (string.IsNullOrEmpty(token)) throw new ArgumentException("A gateway token cannot be empty.", nameof(token));
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);
            Diagnostics.Logger.Debug("[Gateway] 凭据加密完成 codec=dpapi-v1 scope=current-user");
            return Prefix + Convert.ToBase64String(encrypted);
        }

        public static GatewaySecretRead Unprotect(string? stored)
        {
            if (string.IsNullOrEmpty(stored))
            {
                Diagnostics.Logger.Debug("[Gateway] 凭据读取结果 state=Missing codec=dpapi-v1");
                return new GatewaySecretRead { State = GatewaySecretState.Missing };
            }
            if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                Diagnostics.Logger.Warn("[Gateway] 凭据读取失败 reason=unknown-envelope codec=dpapi-v1");
                return new GatewaySecretRead { State = GatewaySecretState.Invalid };
            }
            try
            {
                var payload = Convert.FromBase64String(stored.Substring(Prefix.Length));
                var plain = ProtectedData.Unprotect(payload, Entropy, DataProtectionScope.CurrentUser);
                var token = Encoding.UTF8.GetString(plain);
                // An empty token was never a valid credential; treat a tampered empty plaintext as invalid.
                if (token.Length == 0)
                {
                    Diagnostics.Logger.Warn("[Gateway] 凭据读取失败 reason=empty-plaintext codec=dpapi-v1");
                    return new GatewaySecretRead { State = GatewaySecretState.Invalid };
                }
                Diagnostics.Logger.Debug("[Gateway] 凭据读取结果 state=Valid codec=dpapi-v1");
                return new GatewaySecretRead { State = GatewaySecretState.Valid, Token = token };
            }
            catch (Exception ex)
            {
                Diagnostics.Logger.Warn($"[Gateway] 凭据读取失败 reason=decrypt-error codec=dpapi-v1 error={ex.GetType().Name}");
                return new GatewaySecretRead { State = GatewaySecretState.Invalid };
            }
        }
    }
}
