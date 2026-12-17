using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Nail.Interop;
using Nail.Services;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Color4 = Vortice.Mathematics.Color4;
using Viewport = Vortice.Mathematics.Viewport;
using static Vortice.Direct3D11.D3D11;

namespace Nail.UI
{
    /// <summary>
    /// Owned, non-activating DirectComposition window that presents the warped live
    /// capture. It is disabled so real mouse input passes straight through it; the
    /// WPF editor is the only thing that receives input while editing.
    /// </summary>
    internal sealed class DeformProxyWindow : Form
    {
        private readonly Rectangle _screenBounds;
        private readonly int _width;
        private readonly int _height;
        private readonly bool _initiallyTopmost;

        private ID3D11Device? _device;
        private ID3D11DeviceContext? _context;
        private IDXGISwapChain1? _swapChain;
        private IDCompositionDevice? _dcomp;
        private IDCompositionTarget? _dcompTarget;
        private IDCompositionVisual? _visual;
        private ID3D11Texture2D? _msaaTexture;
        private ID3D11RenderTargetView? _msaaRtv;
        private int _msaaSampleCount;
        private ID3D11VertexShader? _vs;
        private ID3D11PixelShader? _ps;
        private ID3D11InputLayout? _layout;
        private ID3D11RasterizerState? _raster;
        private ID3D11SamplerState? _sampler;
        private ID3D11Texture2D? _texture;
        private ID3D11ShaderResourceView? _srv;
        private int _textureWidth;
        private int _textureHeight;
        private ID3D11Buffer? _vertexBuffer;
        private int _vertexBufferBytes;
        private uint _vertexCount;
        private bool _currentTopmost;
        private bool _suppressed;

        public string? InitializationError { get; private set; }

        public DeformProxyWindow(
            Rectangle screenBounds,
            bool topmost)
        {
            _screenBounds = screenBounds;
            _width = screenBounds.Width;
            _height = screenBounds.Height;
            _initiallyTopmost = topmost;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Bounds = screenBounds;
            BackColor = Color.Black;
            Text = "变形代理";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE
                    | NativeMethods.WS_EX_TRANSPARENT
                    | NativeMethods.WS_EX_LAYERED
                    | NativeMethods.WS_EX_TOOLWINDOW
                    | NativeMethods.WS_EX_NOREDIRECTIONBITMAP;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.SetWindowPos(
                Handle,
                IntPtr.Zero,
                _screenBounds.Left,
                _screenBounds.Top,
                _width,
                _height,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            try
            {
                InitializeGraphics();
            }
            catch (Exception ex)
            {
                InitializationError = ex.Message;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // Layered + transparent makes the layered hit-testing rules pass real
            // input to the window below, even though this is a DirectComposition
            // surface. Keep the window unowned; DeformSession maintains the
            // target's z-order explicitly (see EnsureAboveTarget).
            NativeMethods.SetWindowLongPtr(Handle, NativeMethods.GWLP_HWNDPARENT, IntPtr.Zero);
            NativeMethods.SetLayeredWindowAttributes(Handle, 0, 255, NativeMethods.LWA_ALPHA);
            NativeMethods.EnableWindow(Handle, false);
            if (_initiallyTopmost)
            {
                SetTopmost(true);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_NCHITTEST)
            {
                m.Result = new IntPtr(-1); // HTTRANSPARENT
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposeGraphics();
            base.OnFormClosed(e);
        }

        public void SetTopmost(bool topmost)
        {
            if (IsDisposed || Handle == IntPtr.Zero || _currentTopmost == topmost)
            {
                return;
            }

            _currentTopmost = topmost;
            NativeMethods.SetWindowPos(
                Handle,
                topmost ? NativeMethods.HWND_TOPMOST : NativeMethods.HWND_NOTOPMOST,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        public void EnsureAboveTarget(IntPtr targetHandle, bool targetTopmost)
        {
            if (IsDisposed || Handle == IntPtr.Zero || !NativeMethods.IsWindow(targetHandle))
            {
                return;
            }

            IntPtr above = NativeMethods.GetWindow(targetHandle, NativeMethods.GW_HWNDPREV);
            if (above == Handle)
            {
                return;
            }

            IntPtr insertAfter;
            if (above != IntPtr.Zero)
            {
                insertAfter = above;
            }
            else
            {
                insertAfter = targetTopmost ? NativeMethods.HWND_TOPMOST : IntPtr.Zero;
            }

            NativeMethods.SetWindowPos(
                Handle,
                insertAfter,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        public void SetSuppressed(bool suppressed)
        {
            if (_suppressed == suppressed || IsDisposed || Handle == IntPtr.Zero)
            {
                return;
            }

            _suppressed = suppressed;
            NativeMethods.ShowWindow(Handle, suppressed ? 0 : 4);
        }

        private void InitializeGraphics()
        {
            try
            {
                _device = D3D11CreateDevice(
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0 });
            }
            catch
            {
                _device = D3D11CreateDevice(
                    DriverType.Warp,
                    DeviceCreationFlags.BgraSupport,
                    new[] { FeatureLevel.Level_11_0 });
            }

            _context = _device.ImmediateContext;
            using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
            using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();

            var swapDesc = new SwapChainDescription1
            {
                Width = (uint)_width,
                Height = (uint)_height,
                Format = Format.B8G8R8A8_UNorm,
                Stereo = false,
                SampleDescription = new SampleDescription(1, 0),
                BufferUsage = Usage.RenderTargetOutput,
                BufferCount = 2,
                Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential,
                AlphaMode = AlphaMode.Premultiplied,
                Flags = SwapChainFlags.None,
            };
            _swapChain = factory.CreateSwapChainForComposition(_device, swapDesc, null);

            _dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);
            _dcomp.CreateTargetForHwnd(Handle, true, out _dcompTarget).CheckError();
            _visual = _dcomp.CreateVisual();
            _visual.SetContent(_swapChain).CheckError();
            _dcompTarget!.SetRoot(_visual).CheckError();
            _dcomp.Commit().CheckError();

            string vsSource = @"
struct VSIn { float2 pos : POSITION; float2 uv : TEXCOORD0; };
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VSOut VMain(VSIn i) { VSOut o; o.pos = float4(i.pos, 0, 1); o.uv = i.uv; return o; }
";
            string psSource = @"
Texture2D tex0 : register(t0);
SamplerState samp0 : register(s0);
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
float4 PMain(VSOut i) : SV_Target { return tex0.Sample(samp0, i.uv); }
";
            byte[] vsBytes = Compiler.Compile(vsSource, "VMain", "deform_vs.hlsl", "vs_5_0", ShaderFlags.None, EffectFlags.None).ToArray();
            byte[] psBytes = Compiler.Compile(psSource, "PMain", "deform_ps.hlsl", "ps_5_0", ShaderFlags.None, EffectFlags.None).ToArray();
            _vs = _device.CreateVertexShader(vsBytes, null);
            _ps = _device.CreatePixelShader(psBytes, null);
            _layout = _device.CreateInputLayout(new[]
            {
                new InputElementDescription("POSITION", 0, Format.R32G32_Float, 0, 0),
                new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 8, 0),
            }, vsBytes);

            _raster = _device.CreateRasterizerState(new RasterizerDescription(CullMode.None, FillMode.Solid)
            {
                DepthClipEnable = false,
                MultisampleEnable = true,
            });
            _sampler = _device.CreateSamplerState(new SamplerDescription(
                Filter.MinMagMipLinear,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp,
                TextureAddressMode.Clamp,
                0f, 1, ComparisonFunction.Never, 0f, float.MaxValue));

            foreach (int sampleCount in new[] { 4, 2 })
            {
                if (TryCreateMsaaTarget(sampleCount))
                {
                    return;
                }
            }

            // Single-sample fallback: Render draws directly into the current
            // swap-chain back buffer on this path.
            _msaaSampleCount = 1;
        }

        private bool TryCreateMsaaTarget(int sampleCount)
        {
            try
            {
                var targetDesc = new Texture2DDescription
                {
                    Width = (uint)_width,
                    Height = (uint)_height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription((uint)sampleCount, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget,
                };
                _msaaTexture = _device!.CreateTexture2D(targetDesc);
                _msaaRtv = _device.CreateRenderTargetView(_msaaTexture, null);
                _msaaSampleCount = sampleCount;
                return true;
            }
            catch
            {
                _msaaTexture?.Dispose();
                _msaaRtv?.Dispose();
                _msaaTexture = null;
                _msaaRtv = null;
                return false;
            }
        }

        public unsafe void UploadFrame(IntPtr source, int width, int height, int sourceStride)
        {
            if (_device == null || _context == null || width <= 0 || height <= 0)
            {
                return;
            }

            if (_texture == null || _textureWidth != width || _textureHeight != height)
            {
                _srv?.Dispose();
                _srv = null;
                _texture?.Dispose();
                _textureWidth = width;
                _textureHeight = height;
                var textureDesc = new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write,
                    MiscFlags = ResourceOptionFlags.None,
                };
                _texture = _device.CreateTexture2D(textureDesc);
                _srv = _device.CreateShaderResourceView(_texture, null);
            }

            MappedSubresource mapped = _context.Map(
                _texture,
                0,
                MapMode.WriteDiscard,
                Vortice.Direct3D11.MapFlags.None);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    Buffer.MemoryCopy(
                        (byte*)source + y * sourceStride,
                        (byte*)mapped.DataPointer + y * mapped.RowPitch,
                        mapped.RowPitch,
                        width * 4);
                }
            }
            finally
            {
                _context.Unmap(_texture, 0);
            }
        }

        public unsafe void UpdateMesh(MeshWarpVertex[] vertices)
        {
            if (_device == null || _context == null || vertices.Length == 0)
            {
                return;
            }

            int bytes = vertices.Length * Marshal.SizeOf<MeshWarpVertex>();
            if (_vertexBuffer == null || _vertexBufferBytes < bytes)
            {
                _vertexBuffer?.Dispose();
                _vertexBufferBytes = bytes;
                var bufferDesc = new BufferDescription(
                    (uint)bytes,
                    BindFlags.VertexBuffer,
                    ResourceUsage.Dynamic,
                    CpuAccessFlags.Write,
                    ResourceOptionFlags.None,
                    0);
                _vertexBuffer = _device.CreateBuffer(bufferDesc);
            }

            MappedSubresource mapped = _context.Map(
                _vertexBuffer,
                0,
                MapMode.WriteDiscard,
                Vortice.Direct3D11.MapFlags.None);
            try
            {
                fixed (MeshWarpVertex* source = vertices)
                {
                    Buffer.MemoryCopy(
                        source,
                        (void*)mapped.DataPointer,
                        (long)bytes,
                        (long)bytes);
                }
            }
            finally
            {
                _context.Unmap(_vertexBuffer, 0);
            }

            _vertexCount = (uint)vertices.Length;
        }

        public void Render()
        {
            if (_device == null || _context == null || _swapChain == null || _msaaSampleCount <= 0
                || _vertexCount == 0 || _srv == null || _vertexBuffer == null || _layout == null
                || _raster == null || _sampler == null || _vs == null || _ps == null)
            {
                return;
            }

            ID3D11Texture2D? directBackBuffer = null;
            ID3D11RenderTargetView? directRtv = null;
            try
            {
                ID3D11RenderTargetView renderTarget;
                if (_msaaSampleCount > 1 && _msaaRtv != null)
                {
                    renderTarget = _msaaRtv;
                }
                else
                {
                    directBackBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                    directRtv = _device.CreateRenderTargetView(directBackBuffer, null);
                    renderTarget = directRtv;
                }

                _context.OMSetRenderTargets(renderTarget, null);
                _context.RSSetViewports(new[] { new Viewport(0, 0, _width, _height, 0f, 1f) });
                _context.ClearRenderTargetView(renderTarget, new Color4(0f, 0f, 0f, 0f));
                _context.RSSetState(_raster);
                _context.IASetInputLayout(_layout);
                _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _context.IASetVertexBuffers(
                    0,
                    new[] { _vertexBuffer },
                    new uint[] { (uint)Marshal.SizeOf<MeshWarpVertex>() },
                    new uint[] { 0u });
                _context.VSSetShader(_vs);
                _context.PSSetShader(_ps);
                _context.PSSetShaderResources(0, new[] { _srv });
                _context.PSSetSamplers(0, new[] { _sampler });
                _context.Draw(_vertexCount, 0);

                if (_msaaSampleCount > 1 && _msaaTexture != null)
                {
                    using ID3D11Texture2D backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                    _context.ResolveSubresource(backBuffer, 0, _msaaTexture, 0, Format.B8G8R8A8_UNorm);
                }

                _swapChain.Present(1, PresentFlags.None).CheckError();
            }
            finally
            {
                directRtv?.Dispose();
                directBackBuffer?.Dispose();
            }
        }

        private void DisposeGraphics()
        {
            _srv?.Dispose(); _srv = null;
            _texture?.Dispose(); _texture = null;
            _sampler?.Dispose(); _sampler = null;
            _raster?.Dispose(); _raster = null;
            _layout?.Dispose(); _layout = null;
            _ps?.Dispose(); _ps = null;
            _vs?.Dispose(); _vs = null;
            _vertexBuffer?.Dispose(); _vertexBuffer = null;
            _msaaRtv?.Dispose(); _msaaRtv = null;
            _msaaTexture?.Dispose(); _msaaTexture = null;
            _visual?.Dispose(); _visual = null;
            _dcompTarget?.Dispose(); _dcompTarget = null;
            _dcomp?.Dispose(); _dcomp = null;
            _swapChain?.Dispose(); _swapChain = null;
            _context?.Dispose(); _context = null;
            _device?.Dispose(); _device = null;
            _vertexCount = 0;
            _vertexBufferBytes = 0;
            _textureWidth = 0;
            _textureHeight = 0;
            _msaaSampleCount = 0;
        }
    }
}
