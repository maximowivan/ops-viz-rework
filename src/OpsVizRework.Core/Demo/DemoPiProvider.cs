using OpsVizRework.Core.Pi;

namespace OpsVizRework.Core.Demo;

/// <summary>
/// Демо-провайдер PI: всегда доступен, сеть не используется. Создаёт
/// <see cref="DemoPiReader"/> над встроенным детерминированным архивом.
/// </summary>
public sealed class DemoPiProvider : IPiReaderProvider
{
    public const string ProviderName = DemoNames.ProviderName;

    private readonly DemoPiArchive _archive;

    public DemoPiProvider(DemoPiArchive archive)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public DemoPiProvider(DemoDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        _archive = dataset.Archive;
    }

    public string Name => ProviderName;

    public IPiPointReader? TryCreate(out string log)
    {
        log = $"Демо-PI: встроенный синтетический архив, тегов — {_archive.Tags.Count}; сетевые запросы не выполняются.";
        return new DemoPiReader(_archive);
    }
}

/// <summary>
/// Читатель демо-архива. Детерминированный и потокобезопасный (без изменяемого
/// состояния); значения и фактическое время архивной записи возвращает
/// <see cref="DemoPiArchive"/>. Неизвестный тег не бросает исключение, а даёт
/// PiReading.Error = «тег не найден в демо-архиве».
/// </summary>
public sealed class DemoPiReader : IPiPointReader
{
    private readonly DemoPiArchive _archive;

    public DemoPiReader(DemoPiArchive archive)
    {
        _archive = archive ?? throw new ArgumentNullException(nameof(archive));
    }

    public string ProviderName => DemoPiProvider.ProviderName;

    public DemoPiArchive Archive => _archive;

    public PiReading ReadAt(string tag, DateTime moment) => _archive.ReadAt(tag, moment);

    public PiSeries ReadRange(string tag, DateTime from, DateTime to) => _archive.ReadRange(tag, from, to);

    public void Dispose()
    {
        // Ресурсов нет; ридер можно создавать на каждое чтение.
    }
}
