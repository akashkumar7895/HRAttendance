using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace HRAttendanceMVC.Services.Biometric;

public sealed class ZkPullResult
{
    public bool Ok { get; set; }
    public string DeviceSerial { get; set; } = "";
    public int TotalOnDevice { get; set; }
    public string? Error { get; set; }
    public List<BiometricIncomingPunch> Logs { get; set; } = new();
}

/// <summary>
/// Pure-managed ZKTeco/eSSL TCP puller (port 4370), aligned with BiometricWeb/zk_pull.js.
/// </summary>
public static class ZKTecoTcpPuller
{
    private const ushort CMD_CONNECT = 1000;
    private const ushort CMD_EXIT = 1001;
    private const ushort CMD_OPTIONS_RRQ = 11;
    private const ushort CMD_ATTLOG_RRQ = 13;
    private const ushort CMD_FREE_DATA = 1502;
    private const ushort CMD_PREPARE_DATA = 1500;
    private const ushort CMD_DATA = 1501;
    private const ushort CMD_ACK_OK = 2000;
    private const ushort CMD_ACK_DATA = 2002;
    private const ushort CMD_ACK_UNAUTH = 2005;

    public static async Task<ZkPullResult> PullLogsAsync(
        string ip,
        int port = 4370,
        string expectedSerial = "",
        int timeoutMs = 4000,
        CancellationToken cancellationToken = default)
    {
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await client.ConnectAsync(ip, port, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return new ZkPullResult { Ok = false, Error = $"Timeout connecting to {ip}:{port}" };
        }
        catch (Exception ex)
        {
            return new ZkPullResult { Ok = false, Error = ex.Message };
        }

        ushort sessionId = 0;
        ushort replyId = 0;
        string deviceSerial = "";

        try
        {
            using var stream = client.GetStream();
            stream.ReadTimeout = timeoutMs;
            stream.WriteTimeout = timeoutMs;

            // 1. CMD_CONNECT
            await SendPacketAsync(stream, CMD_CONNECT, 0, replyId++, ReadOnlyMemory<byte>.Empty, timeoutCts.Token);
            var connectPayload = await ReadPacketAsync(stream, timeoutCts.Token);
            if (connectPayload == null || connectPayload.Length < 8)
                return new ZkPullResult { Ok = false, Error = $"Unexpected protocol response from {ip}:{port}" };

            var cmd = BinaryPrimitives.ReadUInt16LittleEndian(connectPayload.AsSpan(0, 2));
            if (cmd == CMD_ACK_UNAUTH)
                return new ZkPullResult { Ok = false, Error = "Machine requires communication password (Comm Key)" };
            if (cmd != CMD_ACK_OK)
                return new ZkPullResult { Ok = false, Error = $"Connect rejected (code {cmd})" };

            sessionId = BinaryPrimitives.ReadUInt16LittleEndian(connectPayload.AsSpan(4, 2));

            // 2. CMD_OPTIONS_RRQ for ~SerialNumber
            var snReq = Encoding.ASCII.GetBytes("~SerialNumber\0");
            await SendPacketAsync(stream, CMD_OPTIONS_RRQ, sessionId, replyId++, snReq, timeoutCts.Token);
            var snPayload = await ReadPacketAsync(stream, timeoutCts.Token);
            if (snPayload != null && snPayload.Length > 8)
            {
                var snCmd = BinaryPrimitives.ReadUInt16LittleEndian(snPayload.AsSpan(0, 2));
                if (snCmd == CMD_ACK_OK)
                {
                    var raw = Encoding.ASCII.GetString(snPayload, 8, snPayload.Length - 8).Split('\0')[0];
                    var m = Regex.Match(raw, @"~SerialNumber=(.+)", RegexOptions.IgnoreCase);
                    if (m.Success) deviceSerial = m.Groups[1].Value.Trim();
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedSerial) &&
                !string.IsNullOrWhiteSpace(deviceSerial) &&
                !string.Equals(deviceSerial, expectedSerial.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return new ZkPullResult
                {
                    Ok = false,
                    DeviceSerial = deviceSerial,
                    Error = $"Serial mismatch: machine is \"{deviceSerial}\", not \"{expectedSerial}\""
                };
            }

            // 3. CMD_ATTLOG_RRQ
            await SendPacketAsync(stream, CMD_ATTLOG_RRQ, sessionId, replyId++, ReadOnlyMemory<byte>.Empty, timeoutCts.Token);
            var attPayload = await ReadPacketAsync(stream, timeoutCts.Token);
            if (attPayload == null || attPayload.Length < 8)
                return new ZkPullResult { Ok = true, DeviceSerial = deviceSerial, TotalOnDevice = 0 };

            var attCmd = BinaryPrimitives.ReadUInt16LittleEndian(attPayload.AsSpan(0, 2));
            var body = attPayload.AsSpan(8);
            var serialForLogs = !string.IsNullOrWhiteSpace(expectedSerial) ? expectedSerial.Trim() : deviceSerial;

            if (attCmd == CMD_ACK_DATA)
            {
                var logs = ParseAttLogs(body.ToArray(), serialForLogs);
                return new ZkPullResult { Ok = true, DeviceSerial = deviceSerial, TotalOnDevice = logs.Count, Logs = logs };
            }

            if (attCmd == CMD_PREPARE_DATA)
            {
                using var ms = new MemoryStream();
                while (true)
                {
                    var chunk = await ReadPacketAsync(stream, timeoutCts.Token);
                    if (chunk == null || chunk.Length < 8) break;
                    var subCmd = BinaryPrimitives.ReadUInt16LittleEndian(chunk.AsSpan(0, 2));
                    if (subCmd == CMD_DATA)
                    {
                        ms.Write(chunk, 8, chunk.Length - 8);
                    }
                    else if (subCmd == CMD_ACK_OK)
                    {
                        break;
                    }
                }

                await SendPacketAsync(stream, CMD_FREE_DATA, sessionId, replyId++, ReadOnlyMemory<byte>.Empty, timeoutCts.Token);
                var rawData = ms.ToArray();
                var withSizePrefix = new byte[4 + rawData.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(withSizePrefix.AsSpan(0, 4), (uint)rawData.Length);
                Buffer.BlockCopy(rawData, 0, withSizePrefix, 4, rawData.Length);

                var logs = ParseAttLogs(withSizePrefix, serialForLogs);
                return new ZkPullResult { Ok = true, DeviceSerial = deviceSerial, TotalOnDevice = logs.Count, Logs = logs };
            }

            return new ZkPullResult { Ok = true, DeviceSerial = deviceSerial, TotalOnDevice = 0 };
        }
        catch (OperationCanceledException)
        {
            return new ZkPullResult { Ok = false, Error = $"Timeout communicating with {ip}:{port}" };
        }
        catch (Exception ex)
        {
            return new ZkPullResult { Ok = false, Error = ex.Message };
        }
        finally
        {
            if (sessionId != 0)
            {
                try
                {
                    using var exitCts = new CancellationTokenSource(500);
                    await SendPacketAsync(client.GetStream(), CMD_EXIT, sessionId, replyId, ReadOnlyMemory<byte>.Empty, exitCts.Token);
                }
                catch { }
            }
        }
    }

    private static async Task SendPacketAsync(
        NetworkStream stream,
        ushort cmd,
        ushort sessionId,
        ushort replyId,
        ReadOnlyMemory<byte> data,
        CancellationToken ct)
    {
        var payload = new byte[8 + data.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0, 2), cmd);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(4, 2), sessionId);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(6, 2), replyId);
        if (!data.IsEmpty)
            data.Span.CopyTo(payload.AsSpan(8));

        var checksum = CreateChecksum(payload);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2, 2), checksum);

        var pkt = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(0, 4), 0x7d825050);
        BinaryPrimitives.WriteUInt32LittleEndian(pkt.AsSpan(4, 4), (uint)payload.Length);
        Buffer.BlockCopy(payload, 0, pkt, 8, payload.Length);

        await stream.WriteAsync(pkt, ct);
    }

    private static async Task<byte[]?> ReadPacketAsync(NetworkStream stream, CancellationToken ct)
    {
        var header = new byte[8];
        if (!await ReadExactAsync(stream, header, ct))
            return null;

        if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4)) != 0x7d825050)
            return null;

        var pktLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
        if (pktLen < 8 || pktLen > 16 * 1024 * 1024)
            return null;

        var payload = new byte[pktLen];
        if (!await ReadExactAsync(stream, payload, ct))
            return null;

        return payload;
    }

    private static async Task<bool> ReadExactAsync(NetworkStream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read <= 0) return false;
            offset += read;
        }
        return true;
    }

    private static ushort CreateChecksum(ReadOnlySpan<byte> buf)
    {
        uint sum = 0;
        for (int i = 0; i < buf.Length; i += 2)
        {
            if (i + 1 < buf.Length)
                sum += BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(i, 2));
            else
                sum += buf[i];

            if (sum > 0xffff)
                sum = (sum & 0xffff) + (sum >> 16);
        }
        return (ushort)(~sum & 0xffff);
    }

    private static string DecodeZkTime(uint t)
    {
        uint sec = t % 60; t /= 60;
        uint min = t % 60; t /= 60;
        uint hr = t % 24; t /= 24;
        uint day = (t % 31) + 1; t /= 31;
        uint mon = (t % 12) + 1; t /= 12;
        uint yr = t + 2000;
        return $"{yr:D4}-{mon:D2}-{day:D2} {hr:D2}:{min:D2}:{sec:D2}";
    }

    private static List<BiometricIncomingPunch> ParseAttLogs(byte[] buf, string serialNo)
    {
        var logs = new List<BiometricIncomingPunch>();
        if (buf.Length < 4) return logs;

        uint totalSize = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0, 4));
        var data = buf.AsSpan(4);

        if (data.Length >= 40 && data.Length % 40 == 0)
        {
            for (int off = 0; off + 40 <= data.Length; off += 40)
            {
                var uid = Encoding.ASCII.GetString(data.Slice(off + 2, 24)).Split('\0')[0].Trim();
                if (string.IsNullOrEmpty(uid))
                    uid = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off, 2)).ToString();
                var state = data[off + 28];
                var timeVal = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 29, 4));
                logs.Add(new BiometricIncomingPunch
                {
                    UserId = uid,
                    PunchTime = DecodeZkTime(timeVal),
                    Inout = state == 1 ? "OUT" : "IN",
                    SerialNo = serialNo
                });
            }
        }
        else if (data.Length >= 16 && data.Length % 16 == 0)
        {
            for (int off = 0; off + 16 <= data.Length; off += 16)
            {
                var uid = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off, 2)).ToString();
                var state = data[off + 3];
                var timeVal = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 4, 4));
                logs.Add(new BiometricIncomingPunch
                {
                    UserId = uid,
                    PunchTime = DecodeZkTime(timeVal),
                    Inout = state == 1 ? "OUT" : "IN",
                    SerialNo = serialNo
                });
            }
        }
        else if (totalSize > 0 && data.Length >= 40)
        {
            for (int off = 0; off + 40 <= data.Length; off += 40)
            {
                var uid = Encoding.ASCII.GetString(data.Slice(off + 2, 24)).Split('\0')[0].Trim();
                if (string.IsNullOrEmpty(uid))
                    uid = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(off, 2)).ToString();
                var state = data[off + 28];
                var timeVal = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(off + 29, 4));
                logs.Add(new BiometricIncomingPunch
                {
                    UserId = uid,
                    PunchTime = DecodeZkTime(timeVal),
                    Inout = state == 1 ? "OUT" : "IN",
                    SerialNo = serialNo
                });
            }
        }

        return logs;
    }
}
