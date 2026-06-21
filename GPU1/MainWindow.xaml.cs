using ComputeSharp;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GPU1
{
    [ThreadGroupSize(DefaultThreadGroupSizes.XY)]
    [GeneratedComputeShaderDescriptor]
    public readonly partial struct MandelbrotShader(ReadWriteTexture2D<Rgba32, float4> texture) : IComputeShader
    {
        public void Execute()
        {
            // Map pixel coordinates to the complex plane: real ∈ [-3.0, 0.5], imag ∈ [-1.5, 1.5]
            float real = ((float)ThreadIds.X / (float)texture.Width  - 0.75f) * 3.5f;
            float imag = ((float)ThreadIds.Y / (float)texture.Height - 0.5f)  * 2.0f;

            float zr = 0.0f;
            float zi = 0.0f;
            int iter = 0;

            while (iter < 256)
            {
                float mag2 = zr * zr + zi * zi;
                if (mag2 >= 4.0f) break;
                float newZr = zr * zr - zi * zi + real;
                zi = 2.0f * zr * zi + imag;
                zr = newZr;
                iter++;
            }

            float4 color;
            if (iter == 256)
            {
                // Inside the set — black
                color = new float4(0.0f, 0.0f, 0.0f, 1.0f);
            }
            else
            {
                // Bernstein polynomial palette cycling 5× across the iteration range
                float t = Hlsl.Frac((float)iter / 256.0f * 5.0f);
                float r = 9.0f  * (1.0f - t) * t * t * t;
                float g = 15.0f * (1.0f - t) * (1.0f - t) * t * t;
                float b = 8.5f  * (1.0f - t) * (1.0f - t) * (1.0f - t) * t;
                color = new float4(r, g, b, 1.0f);
            }

            texture[ThreadIds.X, ThreadIds.Y] = color;
        }
    }

    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            const int width  = 800;
            const int height = 600;

            using var gpu     = GraphicsDevice.GetDefault();
            using var texture = gpu.AllocateReadWriteTexture2D<Rgba32, float4>(width, height);

            var sw = Stopwatch.StartNew();
            gpu.For(width, height, new MandelbrotShader(texture));
            sw.Stop();
            long gpuMs = sw.ElapsedMilliseconds;

            // Copy GPU pixels to CPU
            var pixels = new Rgba32[width * height];
            texture.CopyTo(pixels);

            // Pack into Rgb24 byte array for WPF
            var rawBytes = new byte[width * height * 3];
            for (int i = 0; i < pixels.Length; i++)
            {
                rawBytes[i * 3 + 0] = pixels[i].R;
                rawBytes[i * 3 + 1] = pixels[i].G;
                rawBytes[i * 3 + 2] = pixels[i].B;
            }

            var bitmap = BitmapSource.Create(width, height, 96, 96,
                PixelFormats.Rgb24, null, rawBytes, width * 3);
            bitmap.Freeze();

            OutputImage.Source = bitmap;
            StatusText.Text = $"GPU: {gpu.Name}  |  {width}×{height} rendered in {gpuMs} ms";
        }
    }
}