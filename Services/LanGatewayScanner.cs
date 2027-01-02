using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LibmpvIptvClient.Models;

namespace LibmpvIptvClient.Services
{
    /// <summary>
    /// Produces only bounded, local private IPv4 scan ranges. Public addresses, tunnels and
    /// link-local interfaces are never included, and a /16 interface scans only its own /24.
    /// </summary>
    public static class LanGatewayScanner
    {
        public static IReadOnlyList<GatewayScanRange> GetScanRanges()
        {
            var result = new List<GatewayScanRange>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up)
                    {
                        Diagnostics.Logger.Debug($"[Gateway] 跳过网卡 name={nic.Name} reason=not-up status={nic.OperationalStatus}");
                        continue;
                    }
                    if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
                    {
                        Diagnostics.Logger.Debug($"[Gateway] 跳过网卡 name={nic.Name} reason=unsupported-type type={nic.NetworkInterfaceType}");
                        continue;
                    }
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    IPInterfaceProperties properties;
                    try { properties = nic.GetIPProperties(); }
                    catch (Exception ex)
                    {
                        Diagnostics.Logger.Debug($"[Gateway] 跳过网卡 name={nic.Name} reason=ip-properties-failed error={ex.GetType().Name} message={ex.Message}");
                        continue;
                    }
                    foreach (var info in properties.UnicastAddresses)
                    {
                        if (info.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        var maskBytes = info.IPv4Mask?.GetAddressBytes();
                        if (maskBytes == null || maskBytes.Length != 4)
                        {
                            Diagnostics.Logger.Debug($"[Gateway] 跳过地址 name={nic.Name} address={info.Address} reason=invalid-mask");
                            continue;
                        }
                        uint address = ToUInt(info.Address.GetAddressBytes());
                        uint mask = ToUInt(maskBytes);
                        if (!IsPrivate(address) || mask == 0)
                        {
                            Diagnostics.Logger.Debug($"[Gateway] 跳过地址 name={nic.Name} address={info.Address} reason=not-private-or-mask-zero");
                            continue;
                        }
                        var prefix = CountPrefixBits(mask);
                        if (prefix < 8 || prefix > 30)
                        {
                            Diagnostics.Logger.Debug($"[Gateway] 跳过地址 name={nic.Name} address={info.Address} reason=prefix-out-of-range prefix={prefix}");
                            continue;
                        }
                        uint network;
                        int start, end, hostBits;
                        if (prefix <= 24)
                        {
                            network = address & 0xFFFFFF00u;
                            hostBits = 8;
                            start = 1;
                            end = 254;
                        }
                        else
                        {
                            network = address & mask;
                            hostBits = 32 - prefix;
                            start = 1;
                            end = (1 << hostBits) - 2;
                        }
                        if (end < start)
                        {
                            Diagnostics.Logger.Debug($"[Gateway] 跳过地址 name={nic.Name} address={info.Address} reason=empty-host-range prefix={prefix}");
                            continue;
                        }
                        var cidr = FromUInt(network).ToString() + "/" + (32 - hostBits);
                        if (!seen.Add(cidr)) continue;
                        var gateways = new List<string>();
                        try
                        {
                            foreach (var gateway in properties.GatewayAddresses)
                            {
                                var gatewayAddress = gateway?.Address;
                                var addressBytes = gatewayAddress?.GetAddressBytes();
                                // Only prioritize private IPv4 gateways, matching the subnet
                                // restriction; never turn a routed public address into a scan target.
                                if (addressBytes == null || addressBytes.Length != 4 || !IsPrivate(ToUInt(addressBytes))) continue;
                                var gatewayText = gatewayAddress!.ToString();
                                if (!gateways.Contains(gatewayText)) gateways.Add(gatewayText);
                            }
                        }
                        catch { }
                        var range = new GatewayScanRange
                        {
                            GatewayAddresses = gateways,
                            InterfaceName = nic.Name,
                            Network = cidr,
                            BaseAddress = FromUInt(network).ToString(),
                            LocalAddress = info.Address.ToString(),
                            HostBitMask = hostBits,
                            Start = start,
                            End = end
                        };
                        result.Add(range);
                    }
                }
            }
            catch (Exception ex)
            {
                // A missing/blocked network stack means no auto ranges; manual input remains available.
                Diagnostics.Logger.Warn($"[Gateway] 获取自动扫描网段失败 error={ex.GetType().Name} message={ex.Message}");
            }
            Diagnostics.Logger.Debug($"[Gateway] 自动扫描网段生成 count={result.Count} networks={string.Join(",", result.Select(r => r.Network))}");
            return result;
        }

        public static string GetHostAddress(GatewayScanRange range, int hostNumber)
        {
            if (range == null) throw new ArgumentNullException(nameof(range));
            if (hostNumber < range.Start || hostNumber > range.End) throw new ArgumentOutOfRangeException(nameof(hostNumber));
            uint network = ToUInt(IPAddress.Parse(range.BaseAddress).GetAddressBytes());
            return FromUInt(network + (uint)hostNumber).ToString();
        }

        private static bool IsPrivate(uint address)
        {
            var first = (address >> 24) & 0xFF;
            var second = (address >> 16) & 0xFF;
            return first == 10 ||
                (first == 172 && second >= 16 && second <= 31) ||
                (first == 192 && second == 168);
        }

        private static uint ToUInt(byte[] bytes)
            => ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        private static IPAddress FromUInt(uint value)
            => new IPAddress(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });
        private static int CountPrefixBits(uint mask)
        {
            var count = 0;
            for (var bit = 31; bit >= 0; bit--)
            {
                if ((mask & (1u << bit)) == 0) break;
                count++;
            }
            return count;
        }
    }
}
