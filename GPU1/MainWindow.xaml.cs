using ComputeSharp;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GPU1
{
    [ThreadGroupSize(DefaultThreadGroupSizes.XY)]
    [GeneratedComputeShaderDescriptor]
    public readonly partial struct JuliaShader(
        ReadWriteTexture2D<Rgba32, float4> texture,
        float cx, float cy) : IComputeShader
    {
        public void Execute()
        {
            // Map pixel to the complex plane, z starts at the pixel coordinate
            float zr = ((float)ThreadIds.X / (float)texture.Width  - 0.5f) * 3.5f;
            float zi = ((float)ThreadIds.Y / (float)texture.Height - 0.5f) * 3.5f;
            int iter = 0;

            while (iter < 512)
            {
                float mag2 = zr * zr + zi * zi;
                if (mag2 >= 4.0f) break;
                float newZr = zr * zr - zi * zi + cx;
                zi = 2.0f * zr * zi + cy;
                zr = newZr;
                iter++;
            }

            float4 color;
            if (iter == 512)
            {
                color = new float4(0.0f, 0.0f, 0.0f, 1.0f);
            }
            else
            {
                // Bernstein polynomial palette cycling 7× across the iteration range
                float t = Hlsl.Frac((float)iter / 512.0f * 7.0f);
                float r = 9.0f  * (1.0f - t) * t * t * t;
                float g = 15.0f * (1.0f - t) * (1.0f - t) * t * t;
                float b = 8.5f  * (1.0f - t) * (1.0f - t) * (1.0f - t) * t;
                color = new float4(r, g, b, 1.0f);
            }

            texture[ThreadIds.X, ThreadIds.Y] = color;
        }
    }

    public partial class MainWindow : Window
    {
        private const int Width   = 800;
        private const int Height  = 600;
        private const int MaxIter = 512;

        // GPU animation state
        private bool     _animating   = false;
        private double   _angle       = 0;
        private int      _frameCount  = 0;
        private long     _frameMs     = 0;
        private DateTime _lastFpsTime = DateTime.UtcNow;

        private GraphicsDevice?                     _gpu;
        private ReadWriteTexture2D<Rgba32, float4>? _texture;
        private WriteableBitmap?                    _gpuBitmap;
        private Rgba32[]?                           _pixels;

        public MainWindow() => InitializeComponent();

        protected override void OnClosing(CancelEventArgs e)
        {
            StopGpuAnimation();
            base.OnClosing(e);
        }

        // ── CPU render ───────────────────────────────────────────────────────

        private async void CpuButton_Click(object sender, RoutedEventArgs e)
        {
            CpuButton.IsEnabled = false;
            CpuStatusText.Text = "CPU rendering…";

            var sw = Stopwatch.StartNew();
            var bitmap = await Task.Run(() => RenderJuliaCpu(0.355f, 0.355f));
            sw.Stop();

            CpuImage.Source = bitmap;
            CpuStatusText.Text = $"CPU (Parallel.For)   {Width}×{Height}   {sw.ElapsedMilliseconds} ms";
            CpuButton.IsEnabled = true;
        }

        private static BitmapSource RenderJuliaCpu(float cx, float cy)
        {
            var rawBytes = new byte[Width * Height * 3];

            Parallel.For(0, Height, y =>
            {
                for (int x = 0; x < Width; x++)
                {
                    float zr = (x / (float)Width  - 0.5f) * 3.5f;
                    float zi = (y / (float)Height - 0.5f) * 3.5f;
                    int iter = 0;

                    while (iter < MaxIter && zr * zr + zi * zi < 4.0f)
                    {
                        float newZr = zr * zr - zi * zi + cx;
                        zi = 2.0f * zr * zi + cy;
                        zr = newZr;
                        iter++;
                    }

                    byte r, g, b;
                    if (iter == MaxIter)
                    {
                        r = g = b = 0;
                    }
                    else
                    {
                        float t = (iter / (float)MaxIter * 7.0f) % 1.0f;
                        r = (byte)(MathF.Min(1f, 9.0f  * (1 - t) * t * t * t) * 255);
                        g = (byte)(MathF.Min(1f, 15.0f * (1 - t) * (1 - t) * t * t) * 255);
                        b = (byte)(MathF.Min(1f, 8.5f  * (1 - t) * (1 - t) * (1 - t) * t) * 255);
                    }

                    int idx = (y * Width + x) * 3;
                    rawBytes[idx + 0] = r;
                    rawBytes[idx + 1] = g;
                    rawBytes[idx + 2] = b;
                }
            });

            var bmp = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Rgb24, null, rawBytes, Width * 3);
            bmp.Freeze();
            return bmp;
        }

        // ── GPU animation ────────────────────────────────────────────────────

        private void GpuButton_Click(object sender, RoutedEventArgs e)
        {
            if (_animating) StopGpuAnimation();
            else StartGpuAnimation();
        }

        private void StartGpuAnimation()
        {
            _gpu       = GraphicsDevice.GetDefault();
            _texture   = _gpu.AllocateReadWriteTexture2D<Rgba32, float4>(Width, Height);
            _pixels    = new Rgba32[Width * Height];
            _gpuBitmap = new WriteableBitmap(Width, Height, 96, 96, PixelFormats.Bgra32, null);

            GpuImage.Source = _gpuBitmap;
            _animating      = true;
            _frameCount     = 0;
            _frameMs        = 0;
            _lastFpsTime    = DateTime.UtcNow;

            GpuButton.Content  = "■  Stop";
            GpuStatusText.Text = $"GPU animating on {_gpu.Name}…";
            CompositionTarget.Rendering += OnGpuFrame;
        }

        private void StopGpuAnimation()
        {
            if (!_animating) return;
            CompositionTarget.Rendering -= OnGpuFrame;
            _animating = false;
            _texture?.Dispose();  _texture   = null;
            _gpu?.Dispose();      _gpu       = null;
            _gpuBitmap            = null;
            _pixels               = null;
            GpuButton.Content     = "▶  Start GPU Animation";
        }

        private unsafe void OnGpuFrame(object? sender, EventArgs e)
        {
            if (!_animating || _gpu is null || _texture is null || _gpuBitmap is null) return;

            // Advance c along the Douady rabbit orbit for a continuously morphing fractal
            _angle += 0.015;
            float cx = 0.7885f * MathF.Cos((float)_angle);
            float cy = 0.7885f * MathF.Sin((float)_angle);

            var sw = Stopwatch.StartNew();
            _gpu.For(Width, Height, new JuliaShader(_texture, cx, cy));
            sw.Stop();

            _texture.CopyTo(_pixels!);

            // Write pixels directly into the WriteableBitmap back buffer (zero allocation)
            _gpuBitmap.Lock();
            byte* pDst = (byte*)_gpuBitmap.BackBuffer;
            int   stride = _gpuBitmap.BackBufferStride;
            var   px     = _pixels!;
            for (int y = 0; y < Height; y++)
            {
                byte* row = pDst + y * stride;
                for (int x = 0; x < Width; x++)
                {
                    int pi       = y * Width + x;
                    row[x * 4]     = px[pi].B;   // Bgra32: B
                    row[x * 4 + 1] = px[pi].G;   //         G
                    row[x * 4 + 2] = px[pi].R;   //         R
                    row[x * 4 + 3] = 255;         //         A
                }
            }
            _gpuBitmap.AddDirtyRect(new Int32Rect(0, 0, Width, Height));
            _gpuBitmap.Unlock();

            _frameMs += sw.ElapsedMilliseconds;
            _frameCount++;

            var now = DateTime.UtcNow;
            if ((now - _lastFpsTime).TotalSeconds >= 0.75)
            {
                double fps   = _frameCount / (now - _lastFpsTime).TotalSeconds;
                long   avgMs = _frameMs / _frameCount;
                GpuStatusText.Text = $"GPU   {Width}×{Height}   {avgMs} ms/frame   {fps:F1} fps   ({_gpu.Name})";
                _frameCount  = 0;
                _frameMs     = 0;
                _lastFpsTime = now;
            }
        }
    }
}