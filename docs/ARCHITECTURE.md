# ScamBluetooth – Technische Architektur & Windows-Machbarkeitsanalyse

## 1. Prozess- und Sitzungsarchitektur (Session 0 vs. Session 1+)

Windows trennt Systemdienste (Session 0) strikt von interaktiven Benutzersitzungen (Session 1+). Ein Windows-Dienst in Session 0 kann weder verlässlich benutzerspezifische WASAPI-Endpunkte öffnen noch die WinRT-API `Windows.Media.Audio.AudioPlaybackConnection` (A2DP Sink) pro Benutzersitzung betreiben.

ScamBluetooth trennt deshalb sauber in drei native Komponenten:

1. **`ScamBluetooth.Service` (Session 0 Windows-Dienst)**:
   - Läuft als `LocalSystem` mit automatischem Start.
   - Prüft den Status des Kernel-Treibers `ScamBluetooth.SysVAD`, überwacht `BTAGService` (Windows Bluetooth Audio Gateway) und meldet Systemgesundheit über eine gesicherte Named Pipe (`\\.\pipe\ScamBluetooth.Service.Pipe`).
2. **`ScamBluetooth.AudioHost` (Session 1+ Hintergrundprozess + Tray)**:
   - Läuft dauerhaft in der Benutzersitzung (auch wenn das Hauptfenster geschlossen ist).
   - Steuert die native C++20-Audio-Engine (`ScamBluetooth.AudioEngine.dll`), den WinRT-`BluetoothDeviceManager` sowie den `A2dpSinkHost` (`ScamBluetooth Speaker`).
3. **`ScamBluetooth.App` (WinUI 3 / .NET 8 Desktop-Oberfläche)**:
   - Reine Steuerungs- und Visualisierungsschicht im Electric-Blue-Dark-Design, per Named Pipe (`\\.\pipe\ScamBluetooth.AudioHost.Pipe`) angebunden.

## 2. Virtuelle Schnittstellen (`ScamBluetooth Input` & `ScamBluetooth Output`)

Ein bloßer WASAPI-Loopback erzeugt keine vollwertigen Windows-Audiogeräte. Deshalb enthält das Projekt unter `driver/ScamBluetooth.SysVAD` einen eigenen WDM/KS-WaveRT-Treiber auf Basis der Microsoft-PortCls-/SysVAD-Architektur:

- **`ScamBluetooth Input`**: Erscheint in Windows als Wiedergabe-Endpunkt (Render), dessen WaveRT-DMA-Ringpuffer im Kernel-Mode (`KernelLoopbackPipe`) direkt an einen internen Capture-Pin übergeben wird. Andere Windows-Apps senden Ton dorthin, damit ScamBluetooth ihn abgreift.
- **`ScamBluetooth Output`**: Erscheint in Windows als Aufnahme-Endpunkt (Capture/Mikrofon), der vom internen Render-Pin der ScamBluetooth-Engine gespeist wird. Kommunikations- oder DAW-Programme nehmen diesen Stream als normales Eingabegerät auf.

> **Wichtiger Signaturhinweis:** Windows 10/11 (x64) lädt Kernel-Mode-Treiber (`.sys`) nur mit EV-Code-Signatur/WHQL oder im aktivierten Test-Signing-Modus (`bcdedit /set testsigning on`). Siehe `scripts/install-test-cert.ps1`.

## 3. Bluetooth-Rollen & Verbindliche Machbarkeit

| Komponente | Status | Begründung |
| :--- | :--- | :--- |
| **ScamBluetooth Speaker (A2DP Sink)** | Vollständig nativ umgesetzt | Nutzt `Windows.Media.Audio.AudioPlaybackConnection` (Windows 10 2004+). Der Audio-Abgriff erfolgt isoliert über `ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK)` auf die eigene Host-PID. |
| **ScamBluetooth Microphone (HFP HF)** | Durch Windows blockiert (transparent ausgewiesen) | Windows unterstützt nativ nur HFP Audio Gateway (`BTAGService` Richtung Kopfhörer), aber keine Drittanbieter-Simulation eines Bluetooth-Mikrofons gegenüber Smartphones ohne proprietären `BthEnum.sys`-Profiltreiber. |
| **Modus 2 (Bluetooth → Bluetooth)** | Funktional mit Funk-Einschränkung | Zwei Bluetooth-Geräte werden unabhängig über WASAPI adressiert; bei Nutzung eines einzigen Bluetooth-Adapters teilt sich das Funkmodul die Bandbreite (~120–250 ms Gesamtlatenz). |

## 4. Echtzeit-Audio-Engine & Latenzmessung

- **Keine Allokationen / keine Locks im Audiopfad:** Alle Puffer (`LockFreeRingBuffer`, `AudioConverter`) werden einmalig in `Start()` allokiert.
- **Null unnötiges Resampling:** Identische Sample-Rates und Kanalzahlen laufen im Bypass; abweichende Raten (z. B. 44,1 kHz ↔ 48 kHz oder 16 kHz HFP ↔ 48 kHz) nutzt kubische Hermite-Interpolation.
- **Transparente Latenz:** `MeasuredEngineLatencyMs` summiert reale WASAPI-Stream-Latenzen (`IAudioClient::GetStreamLatency`) und aktuellen Ringbuffer-Füllstand; `EstimatedBluetoothLatencyMs` weist geschätzte Funk-/Codec-Latenzen getrennt aus.
