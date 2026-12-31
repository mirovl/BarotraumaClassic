# Как читать Barotrauma Classic 2.0.0

Пути относятся к распакованному GitHub-комплекту. Начните с `BarotraumaClassic.sln`, `build.py` и `Source/BuildData.props`.

## 1. От пакета к игровой сессии

1. `filelist.xml` и `Content/PluginInfo.xml` задают содержимое пакета и подключение плагина. Проверьте цели `Source/ClientProject/BarotraumaLegacyRestorationClient.csproj` и `Source/ServerProject/BarotraumaLegacyRestorationServer.csproj`. Общие исходники включаются в обе сборки. Обращайте внимание на условия CLIENT и SERVER. Папка `SharedProject` не требует установки третьей DLL.
2. `Source/SharedProject/Core/Plugin.cs`, класс `Plugin`. В `Init` проверьте допуск версии игры, определение владельца пакета, план совместимости, миграцию настроек и `Services.ItemComponentRegistrar.RegisterItemComponents`. Регистрация компонентов должна состояться до создания предметов. Затем идут настройки, команды, регистрация физики и Harmony. `OnContentLoaded` вызывает `OnContentLoadedCore`. На клиенте диспетчер переносит графические операции на основной поток.
3. `Source/ClientProject/Core/Plugin.Client.cs` соединяет меню, спрайты, HUD, карту, анимацию, аудио и `OnClientSettingChanged`. Серверная половина в `Source/ServerProject/Core/Plugin.Server.cs` содержит `OnServerSettingChanged`. Сопоставьте обе с `Source/SharedProject/Configuration/LegacyConfig.cs`, особенно `RegisterClientToggle`, `RegisterServerToggle` и `RegisterOcean`. У локального визуального предпочтения и правила серверной симуляции разные владельцы.
4. `Source/SharedProject/Compatibility/CompatibilityManager.cs`, `RefreshPlan` и `BeginRound`. Проверяйте активный набор пакетов, порядок загрузки и владельца префаба. Совпадения имени мода недостаточно. Политика раунда должна оставаться согласованной до выгрузки.

## 2. Где меняется поведение игры

Harmony работает поверх методов установленной игры. Prefix выполняется до оригинала и иногда отменяет его. Postfix обрабатывает результат, а транспайлер меняет последовательность инструкций. Сначала найдите исходный метод по точной перегрузке, определите условия раннего выхода и проследите вызов с выключенной опцией. У статических перехватчиков важны владелец, порядок, совместное действие с чужими патчами и состояние после Dispose.

- Сравните `Source/ClientProject/Campaign/CampaignMapPatches.cs` с `LegacyCampaignMapManager.cs` из того же каталога. Проверки `NodesReady` и `LinksReady` защищают точки вставки. Во время рисования `MarkerAxis` отдаёт временную ось для маркеров. Список переиспользуется синхронно, сохранять его вне отрисовки нельзя. `BeforeMap` рисует лёд, соединения и станции. `Route` и `Vertex` используют одни экранные концы. `AfterMap` размещает подписи, избегая перекрытия выбранного направления. Сам мир задан в `Source/SharedProject/Campaign/WorldGraph.cs`, `Build`, `ConnectRegion` и `WorldValidation.cs`, `Check`. Изменения рендера не должны менять XML мира.
- Начните чтение терминала с `Source/ClientProject/HUD/LegacyNavigationUI.cs`, `SyncLayout` и `DrawConsoleControlsOnly`. Одно обновление игры допускает несколько отрисовок. Действия мыши потребляются в `ProcessPendingInput`. Проверьте, что при смене субмарины обновляется наличие отдельного монитора. Отдельно прочтите `LegacySonarManager.OnUpdateSonarHudPostfix` и `CurrentEchoes.Paint/Sweep/Draw` в одноимённых файлах. Яркость отметки, скорость физических течений и частота импульсов независимы.
- `Source/ClientProject/UI/LegacySafeFontRenderer.cs`. Проверьте выбор шрифта для строки, блокировку атласа, доступность страницы, символ замены и пустые глифы. Проверка готовности не даёт разрешения освобождать Texture2D на фоновом потоке. `TrimToWidth` теперь общий у реактора и навигации.

## 3. Физика и персонаж

В `Source/SharedProject/Physics/` проследите путь одного шага от `DynamicOcean.EnsureField` и `Flow` к `OceanField.Sample`. Учитываются время, соседние узлы поля, близость скал и станций. Различайте сид кампании, принудительное значение для одного нового поля и состояние текущего поля.

В `HullRoll.cs` сопоставьте `BeforeStep`, `InteriorForces` и `AfterStep` с `VesselDynamics.UpdateMass`, `DistributeBuoyancy` и `InertialAcceleration`. Следите за переводом координат и метров Farseer в экранные единицы. Важны плечо силы при асимметричной воде, ограничение угловой скорости, успокоение перед захватом порта и повторная проверка его доступности. На клиенте смотрите также `Source/ClientProject/Rendering/HullRollRendering.cs`. Кадр наклонённой лодки сам по себе не доказывает правильность коллизий.

В `Physics/Ropes/` начните с `ClassicDivingGear.ValidLink`, затем `RopeWorld.cs`, `ActiveCable.Step`, `Cable.Step` и `Release`. Тяга зависит от удлинения маршрута по сегментам и относительной скорости концов. Сравните спрос до ограничения с `LineSpec.Strength`. Для выяснения причины разрыва сохраняйте `LineStop` до удаления связи. Падение натяжения после отсоединения не раскрывает причины.

`Source/ClientProject/Rendering/Exertion.cs`, `EndTick` и `ReadHealth` используют общий `EnergyBudget.Advance`. Движение после травм смотрите в `InjuryProfile.cs`, равновесие в `CrewSafety.cs`, отображение состояний в `ExertionFeedback.cs`. В `Source/ClientProject/Perception/Mind.cs` проверьте `Tick`, `Possible` и `Reset`. Не смешивайте иллюзию с реальным затоплением или поломкой.

## 4. Состояние мира, сохранение и сеть

- `Source/SharedProject/Atmospherics/Atmosphere.cs`, `Tick`, `PrepareSmoke`, `Save` и `Load`. Сравнивайте кислород, производство и обмен дыма отдельно от визуальной плотности. Проверяйте зазор двери, питание, остаток угля и продолжение фильтрации после тушения.
- `Source/SharedProject/Engineering/PanelProgram.cs`, `Parse` и `Execute`, затем `EngineeringNetwork.cs`, `Encode`, `Unpack` и обработчики клиентских и серверных событий. При сверке новой загрузки важно восстановить и текст программы, и адреса проводов, и фактический сигнал. Одна лишь сборка серверной DLL не проверяет сетевое прохождение.
- `Source/SharedProject/Industry/ClassicIndustryUnit.cs`, `Bore`, `Mine`, `Salvage` и `Mill`. Сопоставьте потребление сырья с созданием результата и `Source/ClientProject/Industry/TerrainExcavation.cs`, `Allowed`, `Cut` и `Clear`. Следите за повторным использованием числового ID предмета.
- `Source/SharedProject/Gameplay/LegacyRevolverReloadPatch.cs`, `RevolverSaveLayout.CanWriteSingleStack`, `SaveContainer`, `SaveEquipment` и `LoadEquipment`. Проверьте и шкаф, и инвентарь персонажа. В `LegacyRevolverRoundLayout.cs` проследите согласование схемы в сетевом протоколе. Самый рискованный случай — смешанные и повреждённые патроны при смене пакета.

## 5. Завершение работы

Сопоставьте `Plugin.Dispose`, `DisposeCore` и `Cleanup` с инициализацией. Флаг остановки и защита от повторного входа должны предшествовать разборке. Проверяйте, кто владеет текстурой, кто только использует её, кто убирает ссылку из живого GUI и когда можно освободить объект. В `Source/ClientProject/Audio/LegacyAudioManager.cs` читайте `GetOrLoadSound`, `GetReadySound`, `UpdateLegacyMusic` и `Dispose` вместе с `ItemComponentSoundGuard.cs`. Пустая очередь звуков не доказывает выгрузку контекста CLR.

В 2.0.0 проверьте `Source/SharedProject/Core/LegacyLogger.cs`. Метод `WarnOnce` запоминает только фиксированные названия операций до сброса логгера. Сначала ищите первое предупреждение. При смене C#-модов перезапускайте процесс, даже если интерфейс уже вернулся к Vanilla. Удержание ссылки на контекст сборки и ошибка освобождения GPU-текстуры имеют разные последствия.
