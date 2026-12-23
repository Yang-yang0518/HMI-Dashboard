using System.Collections.ObjectModel;

namespace HMI_Dashboard;

/// <summary>Owns simulated machine assignment, readings, alarms and per-order production.</summary>
public sealed class ProductionSimulationService
{
    public const int NominalUnitsPerSecond = 4;
    public const int ProductionRecordFlushIntervalSeconds = 5;
    public const double SimulatedFaultProbabilityPerMachineSecond = 0.002;
    private const int AlarmRecoverySeconds = 10;
    private const double DefectProbability = 0.04;
    private const double TemperatureWarningOffset = 10;
    private readonly HmiRepository _repository;
    private readonly Random _random = new();
    private readonly Dictionary<string, ProductionBuffer> _buffers = new();
    private int _elapsedSeconds;

    public ObservableCollection<MachineCard> Machines { get; } = new();
    public ObservableCollection<WorkOrderRow> WorkOrders { get; } = new();
    public double TemperatureLimit { get; set; } = 100;
    public bool HasActiveWorkOrders => WorkOrders.Any(order => order.Status == "生產中");

    public ProductionSimulationService(HmiRepository? repository = null)
    {
        _repository = repository ?? new HmiRepository();
    }

    public void ApplyMachines(IReadOnlyList<MasterDataRow> definitions)
    {
        var active = definitions.Where(row => row.IsActive).OrderBy(row => row.SortOrder).ThenBy(row => row.Code).ToList();
        foreach (var machine in Machines.ToList())
        {
            if (active.All(row => row.Code != machine.MachineId) && machine.CurrentWorkOrderNo == "—")
            {
                Machines.Remove(machine);
                _buffers.Remove(machine.MachineId);
            }
        }
        foreach (var row in active)
        {
            var machine = Machines.FirstOrDefault(item => item.MachineId == row.Code);
            if (machine is null)
            {
                machine = new MachineCard { MachineId = row.Code, Name = row.Name, Temperature = 85, Pressure = 5.5 };
                Machines.Add(machine);
                _buffers[row.Code] = new ProductionBuffer();
            }
            else machine.Name = row.Name;
        }
        for (var index = 0; index < active.Count; index++)
        {
            var current = Machines.ToList().FindIndex(machine => machine.MachineId == active[index].Code);
            if (current >= 0 && current != index) Machines.Move(current, index);
        }
    }

    public void LoadState(IReadOnlyList<MasterDataRow> machines, IReadOnlyList<WorkOrderRow> rows)
    {
        ApplyMachines(machines);
        WorkOrders.Clear();
        foreach (var row in rows) WorkOrders.Add(row);
        foreach (var machine in Machines) SetIdle(machine);

        // Restore persisted assignments first; older in-progress orders get an available simulated machine.
        foreach (var order in WorkOrders.Where(item => item.Status == "生產中"))
        {
            var machine = Machines.FirstOrDefault(item => item.MachineId == order.MachineId && item.CurrentWorkOrderNo == "—");
            if (machine is null)
            {
                machine = Machines.FirstOrDefault(item => item.CurrentWorkOrderNo == "—");
                if (machine is null || !_repository.TryRecoverRunningWorkOrder(order.WorkOrderNo, machine.MachineId))
                    throw new InvalidOperationException($"無法恢復工單 {order.WorkOrderNo} 的機台指派。");
                order.MachineId = machine.MachineId;
            }
            Assign(machine, order);
        }
    }

    public bool TryStartWorkOrder(string workOrderNo, out string message)
    {
        var order = WorkOrders.FirstOrDefault(item => item.WorkOrderNo == workOrderNo);
        if (order is null) { message = "找不到所選工單，請重新整理後再試。"; return false; }
        if (order.Status is "已結束" or "已完成") { message = "此工單已結束，無法再次開始"; return false; }
        if (order.Status == "生產中") { message = "此工單已在生產中"; return false; }
        if (order.Status != "待開始") { message = "只有待開始的工單可以開始"; return false; }
        var machine = Machines.FirstOrDefault(item => item.Status == "待機" && item.CurrentWorkOrderNo == "—");
        if (machine is null) { message = "目前沒有待機中的機台，請稍後再試"; return false; }
        if (!_repository.TryStartWorkOrder(order.WorkOrderNo, machine.MachineId))
        {
            message = "工單或機台狀態已變更，請重新整理後再試。";
            return false;
        }

        order.MachineId = machine.MachineId;
        order.Status = "生產中";
        order.StartedAt ??= DateTime.Now;
        order.EndedAt = null;
        Assign(machine, order);
        message = $"工單 {order.WorkOrderNo} 已指派至 {machine.Name} 並開始生產。";
        return true;
    }

    public async Task CreateWorkOrderAsync(string workOrderNo, MasterDataRow product, int targetQuantity)
    {
        await Task.Run(() => _repository.CreateWorkOrder(workOrderNo, product.Code, targetQuantity));
        WorkOrders.Insert(0, new WorkOrderRow
        {
            WorkOrderNo = workOrderNo,
            Product = product.Name,
            ProductCode = product.Code,
            TargetQuantity = targetQuantity,
            Status = "待開始"
        });
    }

    public bool EndWorkOrder(string workOrderNo)
    {
        var order = WorkOrders.FirstOrDefault(item => item.WorkOrderNo == workOrderNo && item.Status == "生產中");
        if (order is null) return false;
        var machine = Machines.FirstOrDefault(item => item.MachineId == order.MachineId);
        if (machine is not null) Flush(machine, order);
        if (!_repository.FinishWorkOrder(order.WorkOrderNo, "已結束")) return false;
        order.Status = "已結束";
        order.EndedAt = DateTime.Now;
        if (machine is not null) SetIdle(machine);
        return true;
    }

    public SimulationTickResult Tick()
    {
        _elapsedSeconds++;
        var errors = new List<Exception>();
        var result = new SimulationTickResult();

        foreach (var machine in Machines)
        {
            UpdateReadings(machine);
            if (machine.Status == "異常")
            {
                machine.Temperature = Math.Max(60, machine.Temperature - 0.8);
                if (--machine.RecoverySeconds <= 0)
                {
                    machine.WarningActive = false;
                    machine.Status = "運轉中";
                }
                continue;
            }

            var order = WorkOrders.FirstOrDefault(item => item.Status == "生產中" && item.MachineId == machine.MachineId);
            if (order is null)
            {
                machine.Status = "待機";
                machine.CurrentWorkOrderNo = "—";
                continue;
            }

            if (order.Completed >= order.TargetQuantity)
            {
                TryComplete(order, machine, result, errors);
                continue;
            }

            var temperatureAlarm = machine.Temperature >= TemperatureLimit;
            var injectedFault = _random.NextDouble() < SimulatedFaultProbabilityPerMachineSecond;
            if (temperatureAlarm || injectedFault)
            {
                machine.Status = "異常";
                machine.WarningActive = false;
                machine.RecoverySeconds = AlarmRecoverySeconds;
                result.AlarmCount++;
                result.Notices.Add(new SimulationNotice(machine.Name, "異常", machine.Temperature, machine.Pressure, DateTime.Now));
                try { _repository.AddEvent("ALARM", machine.Temperature, machine.Name, order.WorkOrderNo); result.DatabaseWriteSucceeded = true; }
                catch (Exception ex) { errors.Add(ex); }
                continue;
            }

            if (machine.Temperature >= TemperatureLimit - TemperatureWarningOffset)
            {
                machine.Status = "警告";
                if (!machine.WarningActive)
                {
                    machine.WarningActive = true;
                    result.Notices.Add(new SimulationNotice(machine.Name, "警告", machine.Temperature, machine.Pressure, DateTime.Now));
                    try { _repository.AddEvent("WARNING", machine.Temperature, machine.Name, order.WorkOrderNo); result.DatabaseWriteSucceeded = true; }
                    catch (Exception ex) { errors.Add(ex); }
                }
            }
            else
            {
                machine.Status = "運轉中";
                machine.WarningActive = false;
            }

            var quantity = Math.Min(NominalUnitsPerSecond, order.TargetQuantity - order.Completed);
            var good = 0;
            var defect = 0;
            for (var unit = 0; unit < quantity; unit++)
            {
                if (_random.NextDouble() < DefectProbability) defect++;
                else good++;
            }
            order.GoodQuantity += good;
            order.DefectQuantity += defect;
            order.Completed += good + defect;
            result.GoodAdded += good;
            result.DefectAdded += defect;
            _buffers[machine.MachineId].Add(good, defect);

            if (order.Completed >= order.TargetQuantity) TryComplete(order, machine, result, errors);
        }

        if (_elapsedSeconds % ProductionRecordFlushIntervalSeconds == 0)
            foreach (var machine in Machines)
            {
                var order = WorkOrders.FirstOrDefault(item => item.Status == "生產中" && item.MachineId == machine.MachineId);
                if (order is not null)
                    try { result.DatabaseWriteSucceeded |= Flush(machine, order); }
                    catch (Exception ex) { errors.Add(ex); }
            }

        result.DatabaseErrors.AddRange(errors);
        return result;
    }

    public void FlushPendingRecords()
    {
        foreach (var machine in Machines)
        {
            var order = WorkOrders.FirstOrDefault(item => item.Status == "生產中" && item.MachineId == machine.MachineId);
            if (order is not null) Flush(machine, order);
        }
    }

    private void UpdateReadings(MachineCard machine)
    {
        var isIdle = machine.Status == "待機";
        var targetTemperature = isIdle ? 78 : 88;
        var temperatureNoise = isIdle ? 0.6 : 1.8;
        var pressureNoise = isIdle ? 0.06 : 0.18;
        machine.Temperature = Math.Clamp(machine.Temperature + (_random.NextDouble() - 0.5) * temperatureNoise + (targetTemperature - machine.Temperature) * 0.08, 60, 105);
        machine.Pressure = Math.Clamp(machine.Pressure + (_random.NextDouble() - 0.5) * pressureNoise, 3.5, 7.5);
    }

    private void TryComplete(WorkOrderRow order, MachineCard machine, SimulationTickResult result, List<Exception> errors)
    {
        try
        {
            result.DatabaseWriteSucceeded |= Flush(machine, order);
            if (!_repository.FinishWorkOrder(order.WorkOrderNo, "已完成")) return;
            result.DatabaseWriteSucceeded = true;
            order.Status = "已完成";
            order.EndedAt = DateTime.Now;
            SetIdle(machine);
        }
        catch (Exception ex) { errors.Add(ex); }
    }

    private bool Flush(MachineCard machine, WorkOrderRow order)
    {
        var buffer = _buffers[machine.MachineId];
        if (buffer.Good == 0 && buffer.Defect == 0) return false;
        _repository.RecordProduction(order.WorkOrderNo, machine.Name, buffer.Good, buffer.Defect);
        buffer.Clear();
        return true;
    }

    private static void Assign(MachineCard machine, WorkOrderRow order)
    {
        machine.CurrentWorkOrderNo = order.WorkOrderNo;
        machine.Status = "運轉中";
        machine.WarningActive = false;
        machine.RecoverySeconds = 0;
    }

    private static void SetIdle(MachineCard machine)
    {
        machine.CurrentWorkOrderNo = "—";
        machine.Status = "待機";
        machine.WarningActive = false;
        machine.RecoverySeconds = 0;
    }

    private sealed class ProductionBuffer
    {
        public int Good { get; private set; }
        public int Defect { get; private set; }
        public void Add(int good, int defect) { Good += good; Defect += defect; }
        public void Clear() { Good = 0; Defect = 0; }
    }
}

public sealed class SimulationTickResult
{
    public int GoodAdded { get; set; }
    public int DefectAdded { get; set; }
    public int AlarmCount { get; set; }
    public bool DatabaseWriteSucceeded { get; set; }
    public List<Exception> DatabaseErrors { get; } = new();
    public List<SimulationNotice> Notices { get; } = new();
}

public sealed record SimulationNotice(string MachineName, string Status, double Temperature, double Pressure, DateTime OccurredAt);
