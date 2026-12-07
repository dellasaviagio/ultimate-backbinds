using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UltimateBackBinds.Core;

namespace UltimateBackBinds.Device;

/// <summary>
/// Config I/O on the open dongle, handed to an operation queued with
/// <see cref="DongleReader.RunConfigOperation{T}"/>. It exists only while that operation runs on the
/// device thread (polling is paused meanwhile). Every request is bounded by a timeout; replies are
/// matched by cmd and stray replies are skipped.
/// </summary>
public enum ConfigWriteResult
{
    /// <summary>Every chunk acknowledged and the commit acknowledged.</summary>
    Committed,
    /// <summary>A chunk or the commit got no valid acknowledgement.</summary>
    NotAcknowledged,
    /// <summary>The app is exiting: stopped before the next chunk, no commit sent.</summary>
    Stopped,
}

public sealed class ControllerConfigChannel
{
    private const int ChunkTries = 3;
    private const int ReadPasses = 3;
    private const int CommitTimeoutMs = 3000;
    private const int DrainMs = 100;

    private readonly FileStream _stream;
    private readonly Func<bool> _stopRequested;
    private bool _closed;

    internal ControllerConfigChannel(FileStream stream, Func<bool> stopRequested)
    {
        _stream = stream;
        _stopRequested = stopRequested;
    }

    /// <summary>The device failed during the operation (the session is then reopened).</summary>
    public bool Faulted { get; private set; }

    /// <summary>The app asked the reader to stop: finish quickly, start nothing new.</summary>
    public bool StopRequested => _stopRequested();

    internal void Close() => _closed = true;

    private T Guard<T>(Func<T> io)
    {
        if (_closed) throw new InvalidOperationException("O canal de configuração já foi fechado.");
        try
        {
            return io();
        }
        catch
        {
            Faulted = true;
            throw;
        }
    }

    private byte[]? Request(byte[] request, byte cmd, int timeoutMs = DongleReader.IoTimeoutMs) => Guard(() =>
    {
        var reply = DongleReader.Transfer(_stream, request, cmd, 0x00, timeoutMs, maxReplies: timeoutMs > DongleReader.IoTimeoutMs ? 64 : 8);
        // A late reply must not be taken for the next request's answer.
        if (reply == null) DongleReader.DrainInput(_stream, DrainMs);
        return reply;
    });

    private bool Send(byte[] request) => Guard(() => DongleReader.Send(_stream, request));

    private void Drain() => Guard(() => { DongleReader.DrainInput(_stream, DrainMs); return true; });

    /// <summary>
    /// Reads <paramref name="length"/> bytes at <paramref name="offset"/> (cmd 2, ≤ 45-byte chunks,
    /// advancing by each reply's length, which must be 1..requested). A pass that hits any timeout or
    /// bad length is discarded and restarted from scratch (at most 3 passes), so a late reply can
    /// never be taken for another chunk. Null when no pass succeeds.
    /// </summary>
    public byte[]? ReadRange(int offset, int length)
    {
        if (offset < 0 || length <= 0 || offset + length > ControllerConfigLayout.ConfigSize) throw new ArgumentOutOfRangeException(nameof(offset));
        for (int pass = 1; pass <= ReadPasses; pass++)
        {
            if (StopRequested) return null;
            var result = ReadPass(offset, length, out string? problem);
            if (result != null) return result;
            Log.Write($"Controle: leitura de 0x{offset:X3} ({length} B) descartada, passada {pass}: {problem}");
        }
        return null;
    }

    private byte[]? ReadPass(int offset, int length, out string? problem)
    {
        var result = new byte[length];
        int done = 0;
        while (done < length)
        {
            int want = Math.Min(ControllerConfigLayout.MaxChunk, length - done);
            var reply = Request(ControllerConfigProtocol.ReadRequest(offset + done, want), ControllerConfigProtocol.ReadCmd);
            if (reply == null)
            {
                problem = $"sem resposta em 0x{offset + done:X3}";
                return null;
            }
            int got = ControllerConfigProtocol.ReplyLength(reply);
            if (got <= 0 || got > want)
            {
                problem = $"tamanho inesperado ({got}) em 0x{offset + done:X3}";
                Drain();
                return null;
            }
            Array.Copy(reply, ControllerConfigProtocol.PayloadOffset, result, done, got);
            done += got;
        }
        problem = null;
        return result;
    }

    /// <summary>The full 1592-byte config, or null.</summary>
    public byte[]? ReadConfig() => ReadRange(0, ControllerConfigLayout.ConfigSize);

    /// <summary>cur_slot from the official app's 20-byte header read, or null.</summary>
    public ushort? ReadCurrentSlot()
    {
        var reply = Request(ControllerConfigProtocol.SlotReadRequest(), ControllerConfigProtocol.ReadCmd);
        if (reply == null || ControllerConfigProtocol.ReplyLength(reply) < 20) return null;
        return BitConverter.ToUInt16(reply, ControllerConfigProtocol.PayloadOffset + ControllerConfigLayout.CurSlotOffset);
    }

    /// <summary>
    /// Writes the patches like the official app: Reportstate(0), cmd 1 per patch (ack whose length
    /// equals the bytes written, ≤ 3 tries), commit (ack within 3 s), Reportstate(1). An empty list
    /// sends only the commit (for chunks an earlier attempt sent without a confirmed commit). A stop
    /// request is honoured before each chunk and before the commit: then no commit is sent, but
    /// Reportstate(1) still is. <paramref name="sentChunk"/> tells whether any cmd 1 went out.
    /// The caller verifies by reading back.
    /// </summary>
    public ConfigWriteResult WritePatches(IReadOnlyList<ConfigPatch> patches, out bool sentChunk)
    {
        sentChunk = false;
        foreach (var p in patches)
            if (p.Offset < 0 || p.Data.Length == 0 || p.Data.Length > ControllerConfigLayout.MaxChunk || p.End > ControllerConfigLayout.ConfigSize)
                throw new ArgumentException($"Patch inválido {p}.");
        if (!ControllerConfigProtocol.SelfCheck())
        {
            Log.Write("Controle: autoverificação dos pacotes falhou; nada foi gravado.");
            return ConfigWriteResult.NotAcknowledged;
        }
        if (StopRequested) return ConfigWriteResult.Stopped;

        if (!Send(ControllerConfigProtocol.ReportStateRequest(false)))
        {
            Log.Write("Controle: Reportstate(0) não foi enviado; nada foi gravado.");
            return ConfigWriteResult.NotAcknowledged;
        }
        var result = ConfigWriteResult.Committed;
        try
        {
            Thread.Sleep(30);
            foreach (var p in patches)
            {
                if (StopRequested) { result = ConfigWriteResult.Stopped; break; }
                byte[]? ack = null;
                for (int t = 0; t < ChunkTries && ack == null; t++)
                {
                    sentChunk = true;
                    ack = Request(ControllerConfigProtocol.WriteRequest(p.Offset, p.Data), ControllerConfigProtocol.WriteCmd);
                    if (ack != null && ControllerConfigProtocol.ReplyLength(ack) != p.Data.Length)
                    {
                        Log.Write($"Controle: confirmação de {p} com tamanho {ControllerConfigProtocol.ReplyLength(ack)}.");
                        ack = null;
                        Drain();
                    }
                }
                if (ack == null)
                {
                    Log.Write($"Controle: gravação {p} sem confirmação.");
                    result = ConfigWriteResult.NotAcknowledged;
                    break;
                }
            }
            if (result == ConfigWriteResult.Committed)
            {
                Thread.Sleep(100);
                if (StopRequested)
                {
                    result = ConfigWriteResult.Stopped;
                }
                else if (Request(ControllerConfigProtocol.CommitRequest(), ControllerConfigProtocol.CommitCmd, CommitTimeoutMs) == null)
                {
                    Log.Write("Controle: commit sem confirmação em 3 s.");
                    result = ConfigWriteResult.NotAcknowledged;
                }
            }
            if (result == ConfigWriteResult.Stopped) Log.Write("Controle: gravação interrompida porque o app está fechando (sem commit).");
        }
        finally
        {
            if (!Faulted)
            {
                if (!Send(ControllerConfigProtocol.ReportStateRequest(true))) Log.Write("Controle: Reportstate(1) não foi enviado.");
                Thread.Sleep(50);
            }
        }
        return result;
    }

    /// <summary>Reads the patched ranges back; returns the patches whose bytes differ (or could not be read).</summary>
    public List<ConfigPatch> Verify(IReadOnlyList<ConfigPatch> patches)
    {
        var mismatches = new List<ConfigPatch>();
        foreach (var p in patches)
        {
            var actual = ReadRange(p.Offset, p.Data.Length);
            if (actual == null || !actual.AsSpan().SequenceEqual(p.Data)) mismatches.Add(p);
        }
        return mismatches;
    }
}
