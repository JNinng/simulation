# Diagram 06 · Fire Damage to Soil Fertility to Next-Season Crop Quality

```mermaid
sequenceDiagram
  participant Combat as Combat Domain
  participant Events as Event Queue
  participant Rules as Rule Runtime
  participant Spatial as Spatial Resolver
  participant Agri as Agriculture Domain
  participant Calendar as Calendar Domain
  participant Adapter as Calendar→Agriculture Adapter
  participant Crop as Crop Processor
  Combat->>Combat: Commit Damage Transaction
  Combat->>Events: Publish typed DamageResolved v1 (Target as TriggerSignal.Subject)
  Events->>Rules: Wake matching RuleInstance
  Rules->>Rules: Check fire condition and causal budget
  Rules->>Spatial: Resolve bounded nearby Plot refs
  Spatial-->>Rules: Stable sorted TargetSnapshot
  Rules->>Agri: AddSoilAmendmentCommand per target / batch policy
  Agri->>Agri: Validate versions, limits, idempotency
  Agri->>Agri: Commit Soil Field / Plot Version
  Agri->>Events: SoilFertilityChanged / ThresholdCrossed
  Calendar->>Events: SeasonStarted at calendar boundary
  Events->>Adapter: typed SeasonStarted
  Adapter->>Agri: ProcessCropSeasonCommand(CalendarKey, SeasonKey, SeasonOrdinal)
  Agri->>Crop: process relevant crop scope
  Crop->>Agri: Read soil + crop definition
  Crop->>Crop: Deterministic quality/growth calculation
  Crop->>Agri: Commit crop quality state
```

Mod 规则只生成农业公开命令；Combat 不依赖 Agriculture；所有会影响未来结果的数据与队列均参与 Snapshot。


**事件 Payload 契约**：Combat 按已提交的伤害分量发布 `DamageResolved` v1；Rule 通过 `TriggerPayloadFieldNode` 读取 `gsr.combat.damage.type`（EnumId）和 `gsr.combat.damage.amount-applied`（Fixed64），不反序列化为无类型字典。`TriggerSignal.Subject` 是受击 Target，仅作为 Spatial Resolver 的事件锚点。
