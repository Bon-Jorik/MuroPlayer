namespace MuroPlayer.Audio;

public sealed partial class FilePlayer
{
    private readonly List<(uint Type, uint Handle)> _fx = new();
    private EffectChain? _chain;
    private int _chainVersion;

    public void ApplyEffects(EffectChain chain)
    {
        if (_stream == 0 || (_chain == chain && _chainVersion == chain.Version)) return;
        (_chain, _chainVersion) = (chain, chain.Version);

        var active = chain.Items.Where(e => e.Enabled && e.Kind != null).ToList();

        // Если состав и порядок эффектов не менялись — обновляем параметры на месте без щелчков и сброса хвостов.
        bool sameTopology = _fx.Count == active.Count;
        for (int i = 0; sameTopology && i < active.Count; i++)
        {
            if (_fx[i].Type != active[i].Kind!.Type || _fx[i].Handle == 0)
                sameTopology = false;
        }

        if (sameTopology)
        {
            for (int i = 0; i < active.Count; i++)
                SetFxParameters(_fx[i].Handle, active[i]);
            return;
        }

        foreach (var (_, handle) in _fx)
            if (handle != 0) Bass.BASS_ChannelRemoveFX(_stream, handle);
        _fx.Clear();

        for (int i = 0; i < active.Count; i++)
        {
            var kind = active[i].Kind!;
            // Больший приоритет обрабатывается раньше.
            uint fx = Bass.BASS_ChannelSetFX(_stream, kind.Type, active.Count - i);
            _fx.Add((kind.Type, fx));
            if (fx != 0)
                SetFxParameters(fx, active[i]);
        }
    }

    private static void SetFxParameters(uint fx, Effect effect)
    {
        var kind = effect.Kind!;
        var data = new int[8];
        Bass.BASS_FXGetParameters(fx, data);
        for (int p = 0; p < kind.Params.Length && p < effect.Values.Length; p++)
        {
            var info = kind.Params[p];
            float value = Math.Clamp(effect.Values[p], info.Min, info.Max);
            // Целые поля структуры (переключатели, частота Гаргла) пишутся числом, остальные битами float.
            data[p] = info.Integer ? (int)Math.Round(value) : BitConverter.SingleToInt32Bits(value);
        }
        Bass.BASS_FXSetParameters(fx, data);
    }
}
