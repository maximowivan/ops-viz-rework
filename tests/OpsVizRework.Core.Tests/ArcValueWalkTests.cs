using OpsVizRework.Core.Pi;
using Xunit;

namespace OpsVizRework.Core.Tests;

/// <summary>
/// Запасной обход архива через ArcValue (когда RecordedValues не работает): алгоритм
/// проверяется на синтетическом архиве без COM/PI.
/// </summary>
public class ArcValueWalkTests
{
    private static Func<DateTime, (double? Value, DateTime? ArchiveTime)> ArchiveOf(
        params (DateTime Time, double Value)[] records)
    {
        var ordered = records.OrderBy(r => r.Time).ToArray();
        return moment =>
        {
            (DateTime Time, double Value)? best = null;
            foreach (var r in ordered)
                if (r.Time <= moment) best = r;
            return best.HasValue ? (best.Value.Value, best.Value.Time) : (null, null);
        };
    }

    [Fact]
    public void Collect_returns_all_records_in_ascending_order_with_archive_times()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(2);
        var t1 = from.AddMinutes(5);
        var t2 = from.AddMinutes(40).AddSeconds(15);
        var t3 = from.AddMinutes(99);
        var read = ArchiveOf((t1, 10.5), (t2, 11.25), (t3, 12.0));

        var points = PiArcValueWalk.Collect(from, to, read, out var error);

        Assert.Equal("", error);
        Assert.Equal(new[] { t1, t2, t3 }, points.Select(p => p.RequestedAt).ToArray());
        Assert.All(points, p => Assert.Equal(p.RequestedAt, p.Timestamp));
        Assert.Equal(new double?[] { 10.5, 11.25, 12.0 }, points.Select(p => p.Value).ToArray());
    }

    [Fact]
    public void Collect_ignores_records_outside_range_and_keeps_boundary_records()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(1);

        // В диапазоне записей нет: последняя — до from, следующая — после to.
        var empty = PiArcValueWalk.Collect(
            from, to, ArchiveOf((from.AddMinutes(-5), 1.0), (to.AddMinutes(5), 2.0)), out var emptyError);
        Assert.Equal("", emptyError);
        Assert.Empty(empty);

        // Записи ровно на границах входят в диапазон.
        var edge = PiArcValueWalk.Collect(from, to, ArchiveOf((from, 1.0), (to, 2.0)), out var edgeError);
        Assert.Equal("", edgeError);
        Assert.Equal(new[] { from, to }, edge.Select(p => p.RequestedAt).ToArray());
    }

    [Fact]
    public void Collect_fails_with_clear_error_when_archive_time_is_not_returned()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(1);

        var points = PiArcValueWalk.Collect(from, to, _ => (5.0, null), out var error);

        Assert.Empty(points);
        Assert.Contains("время архивной записи", error);
        Assert.Contains("TimeStamp", error);
    }

    [Fact]
    public void Collect_handles_same_record_being_returned_again_when_time_is_rounded()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddSeconds(2);
        var records = new[] { (from, 1.0), (from.AddSeconds(1), 2.0), (to, 3.0) };

        // Сервер округляет момент вверх до секунды: запрос на t-1мс снова возвращает запись t.
        Func<DateTime, (double? Value, DateTime? ArchiveTime)> read = moment =>
        {
            var second = new DateTime(moment.Year, moment.Month, moment.Day, moment.Hour, moment.Minute, moment.Second);
            var roundedUp = second.AddSeconds(moment.Millisecond > 0 ? 1 : 0);
            var found = false;
            double value = 0;
            DateTime time = default;
            foreach (var r in records)
            {
                if (r.Item1 <= roundedUp)
                {
                    found = true;
                    time = r.Item1;
                    value = r.Item2;
                }
            }
            return found ? (value, time) : (null, null);
        };

        var points = PiArcValueWalk.Collect(from, to, read, out var error);

        Assert.Equal("", error);
        Assert.Equal(records.Select(r => r.Item1).ToArray(), points.Select(p => p.RequestedAt).ToArray());
        Assert.Equal(records.Select(r => (double?)r.Item2).ToArray(), points.Select(p => p.Value).ToArray());
    }

    [Fact]
    public void Collect_reports_walk_error_from_reader()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(1);

        var points = PiArcValueWalk.Collect(from, to, moment =>
        {
            if (moment < from.AddMinutes(30)) throw new PiException("сервер недоступен");
            return (1.0, from.AddMinutes(30));
        }, out var error);

        Assert.Single(points);
        Assert.Contains("сервер недоступен", error);
        Assert.Contains("ArcValue(", error);
    }

    [Fact]
    public void Collect_stops_with_error_when_record_limit_is_exceeded()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddMinutes(10);
        var read = ArchiveOf(Enumerable.Range(0, 10).Select(i => (from.AddMinutes(i), (double)i)).ToArray());

        var points = PiArcValueWalk.Collect(from, to, read, out var error, maxRecords: 3);

        Assert.Equal(3, points.Count);
        Assert.Contains("слишком много записей", error);
    }

    [Fact]
    public void Collect_stops_gracefully_when_archive_end_marker_has_no_time()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(1);
        var t1 = from.AddMinutes(10);
        var t2 = from.AddMinutes(20);

        // До первой архивной записи ArcValue отдаёт «пустую» запись без времени (значение 0).
        Func<DateTime, (double? Value, DateTime? ArchiveTime)> read = moment =>
        {
            if (moment >= t2) return (2.0, t2);
            if (moment >= t1) return (1.0, t1);
            return (0.0, null);
        };

        var points = PiArcValueWalk.Collect(from, to, read, out var error);

        Assert.Equal("", error);
        Assert.Equal(new[] { t1, t2 }, points.Select(p => p.RequestedAt).ToArray());
        Assert.Equal(new double?[] { 1.0, 2.0 }, points.Select(p => p.Value).ToArray());
    }

    [Fact]
    public void Collect_skips_initial_record_without_time_and_finds_archive()
    {
        var from = new DateTime(2027, 1, 1, 10, 0, 0);
        var to = from.AddHours(1);
        var t1 = from.AddMinutes(10);
        var t2 = from.AddMinutes(59).AddSeconds(30);

        // На «сейчас» (11:00) и позже ArcValue отдаёт текущий снапшот без времени;
        // в пределах минуты до архивной записи — уже нормальные значения.
        Func<DateTime, (double? Value, DateTime? ArchiveTime)> read = moment =>
        {
            if (moment > t2) return (0.0, null);
            if (moment >= t2) return (2.0, t2);
            if (moment >= t1) return (1.0, t1);
            return (0.0, null);
        };

        var points = PiArcValueWalk.Collect(from, to, read, out var error);

        Assert.Equal("", error);
        Assert.Equal(new[] { t1, t2 }, points.Select(p => p.RequestedAt).ToArray());
        Assert.Equal(new double?[] { 1.0, 2.0 }, points.Select(p => p.Value).ToArray());
    }
}
