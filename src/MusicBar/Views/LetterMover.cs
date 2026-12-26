using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using MusicBar.Infrastructure;
using MusicBar.Services;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MusicBar.Views;

/// <summary>
/// Runs a lyric style's own letter() function (docs/lyrics.md): it is told about every letter of a text and says where the
/// letter goes, how it is turned, sized and coloured this frame. The function is compiled as a pixel shader that draws into
/// a small table, a column for each letter, and run by WARP, Windows' own software Direct3D: the answer is there within the
/// frame without waiting for a graphics card that may be busy, and it works on a PC with none.
/// <para>
/// It runs on a thread of its own. A style whose function never comes back (a loop with no end) costs that thread, not the
/// app: after two seconds it is given up on, its letters stay where the lines put them, and other styles get a new thread.
/// </para>
/// </summary>
internal sealed class LetterMover
{
    /// <summary>The most letters of one text it takes; the rows of what a letter is told, and of what it answers.</summary>
    public const int Most = 256, Told = 5, Said = 4;

    public sealed class Job
    {
        public byte[] Code = [];
        public SkinInputs Inputs;
        public readonly byte[] Audio = new byte[256 * 2 * 4];
        /// <summary><see cref="Told"/> rows of <see cref="Most"/> letters, four numbers each.</summary>
        public readonly float[] In = new float[Most * Told * 4];
        public readonly float[] Out = new float[Most * Said * 4];
        /// <summary>Where every text's letters are (<see cref="LyricCanvas.Letters"/>), for a function that asks; null when it doesn't.</summary>
        public float[]? Letters;
        public long Posted;
        internal readonly ManualResetEventSlim Ready = new();
        internal volatile bool Failed;

        public bool Done => Ready.IsSet;
        public bool Good => Ready.IsSet && !Failed;
    }

    static readonly object Gate = new();
    static LetterMover? _shared;
    static bool _unavailable;
    static readonly ConditionalWeakTable<byte[], object> Stuck = new();

    readonly BlockingCollection<Job> _jobs = [];
    volatile bool _abandoned;

    LetterMover()
    {
        new Thread(Work) { IsBackground = true, Name = "MusicBar.Letters", Priority = ThreadPriority.AboveNormal }.Start();
    }

    /// <summary>This function can't be run here: there is no WARP, or it didn't come back when it was.</summary>
    public static bool Refused(byte[] code) => _unavailable || Stuck.TryGetValue(code, out _);

    /// <summary>Hands a job over and waits a little for it; one not back by then is asked about again next frame (<see cref="Late"/>).</summary>
    public static void Post(Job job, int milliseconds)
    {
        LetterMover mover;
        lock (Gate) mover = _shared ??= new LetterMover();
        job.Posted = Environment.TickCount64;
        job.Failed = false;
        job.Ready.Reset();
        mover._jobs.Add(job);
        job.Ready.Wait(milliseconds);
    }

    /// <summary>A job that has been out for so long that it isn't coming back: its function is refused from now on.</summary>
    public static bool Late(Job job)
    {
        if (job.Done || Environment.TickCount64 - job.Posted < 2000) return false;
        lock (Gate)
        {
            Stuck.AddOrUpdate(job.Code, Gate);
            if (_shared != null) _shared._abandoned = true;
            _shared = null;
        }
        Log.Error("A lyric style's letter() did not finish in two seconds; its letters stay in their places");
        return true;
    }

    // ------------------------------------------------------------------ on its thread

    ID3D11Device? _device;
    ID3D11DeviceContext? _context;
    ID3D11VertexShader? _vertex;
    ID3D11Buffer? _inputs;
    ID3D11Texture2D? _audio, _told, _said, _back, _letters;
    ID3D11ShaderResourceView? _audioView, _toldView, _lettersView;
    ID3D11RenderTargetView? _saidView;
    ID3D11SamplerState? _sampler;
    readonly Dictionary<byte[], ID3D11PixelShader> _shaders = new(ReferenceEqualityComparer.Instance);

    void Work()
    {
        while (!_abandoned)
        {
            // Nothing to move for a while: the device's memory goes back.
            if (!_jobs.TryTake(out var job, 20000))
            {
                Release();
                job = _jobs.Take();
            }
            try
            {
                if (_device == null) Create();
                Run(job);
            }
            catch (Exception ex)
            {
                job.Failed = true;
                // No device: none will do here. Else this one function is what it won't take; asked every frame, it would fail every frame.
                if (_device == null) _unavailable = true;
                else Stuck.AddOrUpdate(job.Code, Gate);
                Release();
                Log.Error("Running a lyric style's letter() failed", ex);
            }
            job.Ready.Set();
        }
        Release();
    }

    void Create()
    {
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, DeviceCreationFlags.None, levels, out var device, out _, out var context).CheckError();
        (_device, _context) = (device!, context!);
        _vertex = _device.CreateVertexShader(SkinLibrary.CompileOwn(SkinGpu.VertexSource, "main", "vs_4_0"));
        _inputs = _device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<SkinInputs>(), BindFlags.ConstantBuffer,
            ResourceUsage.Dynamic, CpuAccessFlags.Write, ResourceOptionFlags.None, 0));
        _audio = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, 256, 2, 1, 1, BindFlags.ShaderResource,
            ResourceUsage.Dynamic, CpuAccessFlags.Write, 1, 0, ResourceOptionFlags.None));
        _audioView = _device.CreateShaderResourceView(_audio);
        _told = _device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float, Most, Told, 1, 1, BindFlags.ShaderResource,
            ResourceUsage.Dynamic, CpuAccessFlags.Write, 1, 0, ResourceOptionFlags.None));
        _toldView = _device.CreateShaderResourceView(_told);
        _letters = _device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float, LyricCanvas.LettersAcross, SkinInputs.TextsMost, 1, 1, BindFlags.ShaderResource,
            ResourceUsage.Dynamic, CpuAccessFlags.Write, 1, 0, ResourceOptionFlags.None));
        _lettersView = _device.CreateShaderResourceView(_letters);
        _said = _device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float, Most, Said, 1, 1, BindFlags.RenderTarget,
            ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None));
        _saidView = _device.CreateRenderTargetView(_said);
        _back = _device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float, Most, Said, 1, 1, BindFlags.None,
            ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0, ResourceOptionFlags.None));
        _sampler = _device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp,
            TextureAddressMode.Clamp, TextureAddressMode.Clamp, 0, 1, ComparisonFunction.Never, new Vortice.Mathematics.Color4(0, 0, 0, 0), 0, float.MaxValue));
    }

    void Release()
    {
        foreach (var shader in _shaders.Values) shader.Dispose();
        _shaders.Clear();
        _sampler?.Dispose();
        _back?.Dispose();
        _saidView?.Dispose();
        _said?.Dispose();
        _lettersView?.Dispose();
        _letters?.Dispose();
        _toldView?.Dispose();
        _told?.Dispose();
        _audioView?.Dispose();
        _audio?.Dispose();
        _inputs?.Dispose();
        _vertex?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
        (_sampler, _back, _saidView, _said, _toldView, _told, _audioView, _audio) = (null, null, null, null, null, null, null, null);
        (_inputs, _vertex, _context, _device, _lettersView, _letters) = (null, null, null, null, null, null);
    }

    unsafe void Run(Job job)
    {
        var context = _context!;
        if (!_shaders.TryGetValue(job.Code, out var shader)) _shaders[job.Code] = shader = _device!.CreatePixelShader(job.Code);

        var mapped = context.Map(_inputs!, MapMode.WriteDiscard, MapFlags.None);
        *(SkinInputs*)mapped.DataPointer = job.Inputs;
        context.Unmap(_inputs!, 0);
        fixed (byte* audio = job.Audio) Fill(_audio!, audio, 256 * 4, 2);
        fixed (float* told = job.In) Fill(_told!, (byte*)told, Most * 16, Told);
        if (job.Letters is { } boxes)
            fixed (float* letters = boxes) Fill(_letters!, (byte*)letters, LyricCanvas.LettersAcross * 16, SkinInputs.TextsMost);

        context.OMSetRenderTargets(_saidView!, null);
        context.RSSetViewport(0, 0, Most, Said, 0, 1);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_vertex!);
        context.PSSetShader(shader);
        context.PSSetConstantBuffer(0, _inputs!);
        context.PSSetShaderResource(1, _audioView!);
        context.PSSetShaderResource(8, _toldView!);
        context.PSSetShaderResource(9, _lettersView!);
        context.PSSetSampler(1, _sampler!);
        context.PSSetSampler(2, _sampler!);
        context.Draw(3, 0);
        context.CopyResource(_back!, _said!);

        context.Map(_back!, 0, MapMode.Read, MapFlags.None, out var read).CheckError();
        fixed (float* said = job.Out)
            for (int row = 0; row < Said; row++)
                Buffer.MemoryCopy((byte*)read.DataPointer + row * read.RowPitch, (byte*)said + row * Most * 16, Most * 16, Most * 16);
        context.Unmap(_back!, 0);
    }

    unsafe void Fill(ID3D11Texture2D texture, byte* from, int rowBytes, int rows)
    {
        var mapped = _context!.Map(texture, 0, MapMode.WriteDiscard, MapFlags.None);
        for (int y = 0; y < rows; y++) Buffer.MemoryCopy(from + y * rowBytes, (byte*)mapped.DataPointer + y * mapped.RowPitch, rowBytes, rowBytes);
        _context.Unmap(texture, 0);
    }
}
