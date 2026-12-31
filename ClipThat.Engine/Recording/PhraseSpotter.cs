using SherpaOnnx;

namespace ClipThat.Engine.Recording;

/// <summary>Spots "Clip that" in speech. Runs entirely on this PC, and keeps no sound.</summary>
internal sealed class PhraseSpotter : IDisposable
{
    private readonly KeywordSpotter _spotter;
    private readonly OnlineStream _stream;

    public PhraseSpotter(float boost = 1, float threshold = 0.25f, string phrases = "phrase.txt")
    {
        // The library only understands simple characters in paths, so it gets relative ones. Any folder name works this way.
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        const string folder = "voice";
        foreach (var file in new[] { "encoder.onnx", "decoder.onnx", "joiner.onnx", "tokens.txt", phrases })
            if (!File.Exists(Path.Combine(folder, file))) throw new FileNotFoundException($"voice\\{file} is missing"); // the library would end the program
        var config = new KeywordSpotterConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Transducer.Encoder = Path.Combine(folder, "encoder.onnx");
        config.ModelConfig.Transducer.Decoder = Path.Combine(folder, "decoder.onnx");
        config.ModelConfig.Transducer.Joiner = Path.Combine(folder, "joiner.onnx");
        config.ModelConfig.Tokens = Path.Combine(folder, "tokens.txt");
        config.ModelConfig.NumThreads = 1;
        config.ModelConfig.Provider = "cpu";
        config.KeywordsScore = boost;
        config.KeywordsThreshold = threshold;
        config.KeywordsFile = Path.Combine(folder, phrases); // split into pieces the way the model was taught
        _spotter = new KeywordSpotter(config);
        _stream = _spotter.CreateStream();
    }

    /// <summary>Takes one channel at 48 kHz, and returns true when the phrase has just been said.</summary>
    public bool Heard(float[] samples)
    {
        _stream.AcceptWaveform(48000, samples);
        var heard = false;
        while (_spotter.IsReady(_stream))
        {
            _spotter.Decode(_stream);
            if (_spotter.GetResult(_stream).Keyword is not { Length: > 0 } keyword) continue;
            heard |= keyword.StartsWith("CLIP");
            _spotter.Reset(_stream);
        }
        return heard;
    }

    public void Dispose()
    {
        _stream.Dispose();
        _spotter.Dispose();
    }
}
