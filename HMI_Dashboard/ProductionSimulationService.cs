using System.Collections.ObjectModel;

namespace HMI_Dashboard;

/// <summary>Owns simulated machine assignment, readings, alarms and per-order production.</summary>
public sealed class ProductionSimulationService
{
    public const int NominalUnitsPerSecond = 4;
    public const int LotSize = 50;
    public const int ProductionRecordFlushIntervalSeconds = 5;
    public const double SimulatedFaultProbabilityPerMachineSecond = 0.002;
    private const int AlarmRecoverySeconds = 10;
    private const double DefectProbability = 0.04;
    private const double TemperatureWarningOffset = 10;
    private readonly HmiRepository _repository;
    private readonly Random _random = new();
    private readonly Dictionary<string, ProductionBuffer> _buffers = new();
    private readonly Dictionary<string, LotInfo> _lots = new();
    private readonly Dictionary<string, DowntimeInfo> _downtimes = new();
    private IReadOnlyList<MasterDataRow> _reasons = Array.Empty<MasterDataRow>();
    private int _elapsedSeconds;

    public ObservableCollection<MachineCard> Machines { get; } = new();
    public ObservableCollection<WorkOrderRow> WorkOrders { get; } = new();
    public double TemperatureLimit { get; set; } = 100;
    public bool HasActiveWorkOrders => WorkOrders.Any(order => order.Status == "生產中");

    public ProductionSimulationService(HmiRepository? repository = null)
    {
        _repository = repository ?? new HmiRepository();
    }

    public void ApplyDefectReasons(IReadOnlyList<MasterDataRow> reasons) =>
        _reasons = reasons.Where(reason => reason.IsActive).ToList();

    public string? CurrentLot(string? machineId) =>
        machineId is not null && _lots.TryGetValue(machineId, out var lot) ? lot.LotNo : null;

    public void ApplyMachines(IReadOnlyList<MasterDataRow> definitions)
    {
        var names = definitions.ToDictionary(row => row.Code, row => row.Name);
        foreach (var order in WorkOrders)
            if (order.MachineId is not null && names.TryGetValue(order.MachineId, out var name)) order.MachineName = name;
        var active = definitions.Where(row => row.IsActive).OrderBy(row => row.SortOrder).ThenBy(row => row.Code).ToList();
        foreach (var machine in Machines.ToList())
        {
            if (active.All(row => row.Code != machine.MachineId) && machine.CurrentWorkOrderNo == "—" && !_downtimes.ContainsKey(machine.MachineId))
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

    public void RestoreDowntimes(IReadOnlyList<DowntimeInfo> records)
    {
        _downtimes.Clear();
        foreach (var record in records)
        {
            _downtimes[record.MachineId] = record;
            var machine = Machines.FirstOrDefault(item => item.MachineId == record.MachineId);
            if (machine is not null) ApplyDowntime(machine, record);
        }
    }

    public void StopMachine(string machineId, string reason, string? note)
    {
        var machine = Machines.FirstOrDefault(item => item.MachineId == machineId)
            ?? throw new InvalidOperationException("找不到機台。");
        if (!machine.CanStop || _downtimes.ContainsKey(machineId)) throw new InvalidOperationException("機台目前無法停機。");
        var order = WorkOrders.FirstOrDefault(item => item.MachineId == machineId && item.Status == "生產中");
        if (order is not null) Flush(machine, order);
        var record = _repository.StartDowntime(machineId, order?.WorkOrderNo, reason, "手動", note);
        _downtimes[machineId] = record;
        ApplyDowntime(machine, record);
    }

    public void ResumeMachine(string machineId)
    {
        if (!_downtimes.TryGetValue(machineId, out var record)) throw new InvalidOperationException("找不到進行中的停機紀錄。");
        _repository.EndDowntime(record.Id);
        _downtimes.Remove(machineId);
        var machine = Machines.FirstOrDefault(item => item.MachineId == machineId);
        if (machine is null) return;
        machine.DowntimeReason = null;
        var order = WorkOrders.FirstOrDefault(item => item.MachineId == machineId && item.Status == "生產中");
        if (order is null) SetIdle(machine);
        else Assign(machine, order);
    }

    private static void ApplyDowntime(MachineCard machine, DowntimeInfo record)
    {
        machine.DowntimeReason = record.ReasonName;
        machine.Status = record.Source == "系統自動" ? "異常" : "停機";
        machine.WarningActive = false;
    }

    public void LoadState(IReadOnlyList<MasterDataRow> machines, IReadOnlyList<WorkOrderRow> rows,
        IReadOnlyList<DowntimeInfo> downtimes)
    {
        ApplyMachines(machines);
        _lots.Clear();
        WorkOrders.Clear();
        foreach (var row in rows) WorkOrders.Add(row);
        foreach (var machine in Machines) SetIdle(machine);

        // Restore persisted assignments first; older in-progress orders get an available simulated machine.
        foreach (var order in WorkOrders.Where(item => item.Status == "生產中"))
        {
            var machine = Machines.FirstOrDefault(item => item.MachineId == order.MachineId && item.CurrentWorkOrderNo == "—");
            if (machine is null)
            {
                machine = Machines.FirstOrDefault(item => item.CurrentWorkOrderNo == "—" && downtimes.All(d => d.MachineId != item.MachineId));
                if (machine is null || !_repository.TryRecoverRunningWorkOrder(order.WorkOrderNo, machine.MachineId))
                    throw new InvalidOperationException($"無法恢復工單 {order.WorkOrderNo} 的機台指派。");
                order.MachineId = machine.MachineId;
                order.MachineName = machine.Name;
            }
            Assign(machine, order);
            var lot = _repository.RecoverLot(order.WorkOrderNo, machine.MachineId, order.TargetQuantity - order.Completed, LotSize);
            if (lot is not null) _lots[machine.MachineId] = lot;
        }
        RestoreDowntimes(downtimes);
    }

    public bool TryStartWorkOrder(string workOrderNo, string? machineId, out string message)
    {
        var order = WorkOrders.FirstOrDefault(item => item.WorkOrderNo == workOrderNo);
        if (order is null) { message = "找不到所選工單，請重新整理後再試。"; return false; }
        if (order.Status is "已結束" or "已完成") { message = "此工單已結束，無法再次開始"; return false; }
        if (order.Status == "生產中") { message = "此工單已在生產中"; return false; }
        if (order.Status != "待開始") { message = "只有待開始的工單可以開始"; return false; }
        if (_reasons.Count == 0) { message = "請先啟用至少一個不良原因。"; return false; }
        if (order.Completed >= order.TargetQuantity) { message = "工單產量已達目標，無法開始。"; return false; }
        var machine = Machines.FirstOrDefault(item => (machineId is null || item.MachineId == machineId)
            && item.Status == "待機" && item.CurrentWorkOrderNo == "—");
        if (machine is null) { message = "該機台目前無法使用，請重新選擇"; return false; }
        var lot = _repository.TryStartWorkOrder(order.WorkOrderNo, machine.MachineId, Math.Min(LotSize, order.TargetQuantity - order.Completed));
        if (lot is null)
        {
            message = "該機台目前無法使用，請重新選擇";
            return false;
        }

        order.MachineId = machine.MachineId;
        order.MachineName = machine.Name;
        order.Status = "生產中";
        order.StartedAt ??= DateTime.Now;
        order.EndedAt = null;
        _lots[machine.MachineId] = lot;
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
        if (machine is not null && _lots.TryGetValue(machine.MachineId, out var lot))
            SaveLot(machine, lot, order.Completed >= order.TargetQuantity ? "已完成" : "已中止",
                order.Completed >= order.TargetQuantity ? "已完成" : "已結束");
        else if (!_repository.FinishWorkOrder(order.WorkOrderNo, "已結束")) return false;
        order.Status = order.Completed >= order.TargetQuantity ? "已完成" : "已結束";
        order.EndedAt = DateTime.Now;
        if (machine is not null)
        {
            _lots.Remove(machine.MachineId);
            if (_downtimes.ContainsKey(machine.MachineId)) machine.CurrentWorkOrderNo = "—";
            else SetIdle(machine);
        }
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
            if (_downtimes.TryGetValue(machine.MachineId, out var downtime))
            {
                if (downtime.Source == "系統自動")
                {
                    machine.Temperature = Math.Max(60, machine.Temperature - 0.8);
                    if ((DateTime.Now - downtime.StartedAt).TotalSeconds >= AlarmRecoverySeconds)
                        try { ResumeMachine(machine.MachineId); }
                        catch (Exception ex) { errors.Add(ex); }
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
            if (!_lots.TryGetValue(machine.MachineId, out var lot)) continue;
            if (lot.Completed >= lot.PlannedQuantity)
            {
                try { SaveLot(machine, lot, "已完成", null, Math.Min(LotSize, order.TargetQuantity - order.Completed)); }
                catch (Exception ex) { errors.Add(ex); }
                continue;
            }

            var temperatureAlarm = machine.Temperature >= TemperatureLimit;
            var injectedFault = _random.NextDouble() < SimulatedFaultProbabilityPerMachineSecond;
            if (temperatureAlarm || injectedFault)
            {
                try
                {
                    Flush(machine, order);
                    var record = _repository.StartDowntime(machine.MachineId, order.WorkOrderNo, "DT04", "系統自動", null);
                    _downtimes[machine.MachineId] = record;
                    ApplyDowntime(machine, record);
                }
                catch (Exception ex) { errors.Add(ex); continue; }
                result.AlarmCount++;
                result.Notices.Add(new SimulationNotice(machine.Name, "異常", machine.Temperature, machine.Pressure, DateTime.Now));
                try { _repository.AddEvent("ALARM", machine.Temperature, machine.Name, order.WorkOrderNo, lot.LotNo); result.DatabaseWriteSucceeded = true; }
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
                    try { _repository.AddEvent("WARNING", machine.Temperature, machine.Name, order.WorkOrderNo, lot.LotNo); result.DatabaseWriteSucceeded = true; }
                    catch (Exception ex) { errors.Add(ex); }
                }
            }
            else
            {
                machine.Status = "運轉中";
                machine.WarningActive = false;
            }

            var quantity = Math.Min(NominalUnitsPerSecond, Math.Min(order.TargetQuantity - order.Completed, lot.PlannedQuantity - lot.Completed));
            var good = 0;
            var defect = 0;
            for (var unit = 0; unit < quantity; unit++)
            {
                if (_reasons.Count > 0 && _random.NextDouble() < DefectProbability)
                {
                    defect++;
                    _buffers[machine.MachineId].AddReason(PickReason());
                }
                else good++;
            }
            order.GoodQuantity += good;
            order.DefectQuantity += defect;
            order.Completed += good + defect;
            result.GoodAdded += good;
            result.DefectAdded += defect;
            _buffers[machine.MachineId].Add(good, defect);
            _lots[machine.MachineId] = lot with { GoodQuantity = lot.GoodQuantity + good, DefectQuantity = lot.DefectQuantity + defect };

            if (order.Completed >= order.TargetQuantity) TryComplete(order, machine, result, errors);
            else if (_lots[machine.MachineId].Completed >= lot.PlannedQuantity)
            {
                try
                {
                    SaveLot(machine, _lots[machine.MachineId], "已完成", null, Math.Min(LotSize, order.TargetQuantity - order.Completed));
                    result.DatabaseWriteSucceeded = true;
                }
                catch (Exception ex) { errors.Add(ex); }
            }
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
            if (_lots.TryGetValue(machine.MachineId, out var lot))
                SaveLot(machine, lot, "已完成", "已完成");
            else if (!_repository.FinishWorkOrder(order.WorkOrderNo, "已完成")) return;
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
        if (!_lots.TryGetValue(machine.MachineId, out var lot)) throw new InvalidOperationException("找不到進行中的批號。");
        SaveLot(machine, lot);
        return true;
    }

    private void SaveLot(MachineCard machine, LotInfo lot, string? status = null, string? orderStatus = null, int? nextPlanned = null)
    {
        var buffer = _buffers[machine.MachineId];
        var next = _repository.SaveLotProgress(lot, machine.Name, buffer.Good, buffer.Reasons, status, orderStatus, nextPlanned);
        buffer.Clear();
        if (status is not null)
        {
            _lots.Remove(machine.MachineId);
            if (next is not null) _lots[machine.MachineId] = next;
        }
    }

    private string PickReason()
    {
        int[] weights = [40, 25, 15, 10, 10];
        var weighted = _reasons.Where(reason => reason.Code is "D01" or "D02" or "D03" or "D04" or "D05").ToList();
        if (weighted.Count != 5) return _reasons[_random.Next(_reasons.Count)].Code;
        var roll = _random.Next(100);
        for (var index = 0; index < weights.Length; index++)
        {
            roll -= weights[index];
            if (roll < 0) return $"D{index + 1:00}";
        }
        return weighted[0].Code;
    }

    private static void Assign(MachineCard machine, WorkOrderRow order)
    {
        machine.CurrentWorkOrderNo = order.WorkOrderNo;
        machine.Status = "運轉中";
        machine.WarningActive = false;
        machine.RecoverySeconds = 0;
        machine.DowntimeReason = null;
    }

    private static void SetIdle(MachineCard machine)
    {
        machine.CurrentWorkOrderNo = "—";
        machine.Status = "待機";
        machine.WarningActive = false;
        machine.RecoverySeconds = 0;
        machine.DowntimeReason = null;
    }

    private sealed class ProductionBuffer
    {
        public int Good { get; private set; }
        public int Defect { get; private set; }
        public Dictionary<string, int> Reasons { get; } = new();
        public void AddReason(string code) => Reasons[code] = Reasons.GetValueOrDefault(code) + 1;
        public void Add(int good, int defect) { Good += good; Defect += defect; }
        public void Clear() { Good = 0; Defect = 0; Reasons.Clear(); }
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
