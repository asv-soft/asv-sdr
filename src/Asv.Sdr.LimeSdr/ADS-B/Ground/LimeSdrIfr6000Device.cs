using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ZLogger;

namespace Asv.Sdr.LimeSdr;


public class LimeSdrIfr6000Device : LimeSdrCustomDevice, ILimeSdrIfr6000Device
{
    private readonly LimeSdrDeviceConfig _config;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _dfRequestLock = new(1, 1);
    private double _delayOffsetAc = 0;
    private double _delayOffsetS = 0;
    private uint? _modeSExpectedIcao;
    private const int DefaultDfPollIntervalMs = 10;
    private const int DefaultDfResponseTimeoutMs = 100;
    private const int UfSwitchSettleDelayMs = 12;
    private const uint ModeSBroadcastIcao = 0xFFFFFF;
    
    private const ushort ModeAcFreqOffset_15_0              = 0x0300; // Отклонение частоты RF ответов от 1090 МГц// в килогерцах // -- RD // signed
    private const ushort ModeAResp_15_0_InternAddr          = 0x0301; // (0,0,С1,А1,С2,А2,С4,А4,Х,В1,D1,В2,D2,В4,D4,SPI) -- RD
    private const ushort ModeCResp_15_0_InternAddr          = 0x0302; // (0,0,С1,А1,С2,А2,С4,А4,Х,В1,D1,В2,D2,В4,D4,0) -- RD
    private const ushort ModeSFreqOffset_15_0               = 0x0303; // Отклонение частоты RF ответов от 1090 МГц// в килогерцах // -- RD // signed
    private const ushort ReplyRatio_A_15_8_C_7_0_InternAddr = 0x0304; // Raw A/C reply counts for the configured FPGA batch size -- RD
    
    private const ushort P1_P3_SpacingOffset_A_15_8_C_7_0_InternAddr = 0x0305; // Отклонение от кодового расстояния 8/21 мкс кода A/C для запросов, signed, в тактах, один такт 0,025 мкс  -- WR
    
    private const ushort ModeA_C_Control = 0x0306; // 
    private const ushort ModeS_Control = 0x0306;
    private const ushort AdsB_Control = 0x0306;
    
    private const ushort Width_A_F1_15_8_F2_7_0 = 0x0307;  // средняя ширина ответных кадрирующих импульсов для кода A, в тактах, один такт 0,025 мкс	-- RD
    private const ushort Width_C_F1_15_8_F2_7_0 = 0x0308;  // ширина ответных кадрирующих импульсов для кода C, в тактах, один такт 0,025 мкс	-- RD
    private const ushort F1_F2_Spacing_A_15_8_C_7_0 = 0x0309;  // Отклонение ответных кадрирующих импульсов от кодового расстояния 20,3 мкс, signed, в тактах, один такт 0,025 мкс  -- RD
    
    private const ushort Reply_Delay_A_15_0 = 0x030A;  // Задержка ответов А, на откалиброванном приборе нулевая дальность должна быть: 3 мкс для А/С и 128 мкс для межрижимого ответа ответчика S, signed, в тактах, один такт 0,025 мкс	-- RD
    private const ushort Reply_Jitter_A_15_0 = 0x030B;  // Джиттер задержки ответов (Разница между самой длинной и короткой задержкой в серии запрос-ответов(200шт например))-- RD
    private const ushort Reply_Delay_C_15_0 = 0x030C;  // Задержка ответов C, на откалиброванном приборе нулевая дальность должна быть: 3 мкс для А/С и 128 мкс для межрижимого ответа ответчика S, signed, в тактах, один такт 0,025 мкс	-- RD
    private const ushort Reply_Jitter_C_15_0 = 0x030D;  // Джиттер задержки ответов (Разница между самой длинной и короткой задержкой в серии запрос-ответов(200шт например))-- RD

    private const ushort ReplyRatioS_7_0 = 0x030E;
    
    private const ushort DF_RX_111_96 = 0x030F;
    private const ushort DF_RX_95_80 = 0x0310;
    private const ushort DF_RX_79_64 = 0x0311;
    private const ushort DF_RX_63_48 = 0x0312;
    private const ushort DF_RX_47_32 = 0x0313;
    private const ushort DF_RX_31_16 = 0x0314;
    private const ushort DF_RX_15_0 = 0x0315;

    private const ushort UF_TX_111_96 = 0x0316;
    private const ushort UF_TX_95_80 = 0x0317;
    private const ushort UF_TX_79_64 = 0x0318;
    private const ushort UF_TX_63_48 = 0x0319;
    private const ushort UF_TX_47_32 = 0x031A;
    private const ushort UF_TX_31_16 = 0x031B;
    private const ushort UF_TX_15_0 = 0x031C;
    
    private const ushort ReplyDelayS = 0x031D;       // Нулевая дальность (нулевая дальность = 128 мкс), signed, в тактах, один такт 0,025 мкс	-- RD
    private const ushort ReplyJitterS = 0x031E;      // Джиттер задержки ответов (Разница между самой длинной и короткой задержкой в серии запрос-ответов(200шт например))-- RD

    private const ushort BDS_05_Ev_CNT_Period_15_0 = 0x031F;   // --RD -- BDS_05_Ev_CNT(7:0) & BDS_05_Ev_Period(7:0); period step is 0.2s, 0xFF means infinity
    private const ushort BDS_05_Odd_CNT_Period_15_0 = 0x0320;  // --RD -- BDS_05_Odd_CNT(7:0) & BDS_05_Odd_Period(7:0)
    private const ushort BDS_06_Ev_CNT_Period_15_0 = 0x0321;   // --RD -- BDS_06_Ev_CNT(7:0) & BDS_06_Ev_Period(7:0)
    private const ushort BDS_06_Odd_CNT_Period_15_0 = 0x0322;  // --RD -- BDS_06_Odd_CNT(7:0) & BDS_06_Odd_Period(7:0)
    private const ushort BDS_08_CNT_Period_15_0 = 0x0323;      // --RD -- BDS_08_CNT(7:0) & BDS_08_Period(7:0)
    private const ushort BDS_09_Vel_CNT_Period_15_0 = 0x0324;  // --RD -- BDS_09_VEL_CNT(7:0) & BDS_09_VEL_Period(7:0)
    private const ushort BDS_09_Air_CNT_Period_15_0 = 0x0325;  // --RD -- BDS_09_AIR_CNT(7:0) & BDS_09_AIR_Period(7:0)
    private const ushort BDS_0A_CNT_Period_15_0 = 0x0326;      // --RD -- BDS_0A_CNT(7:0) & BDS_0A_Period(7:0)
    private const ushort BDS_61_E_CNT_Period_15_0 = 0x0327;    // --RD -- BDS_61_E_CNT(7:0) & BDS_61_E_Period(7:0)
    private const ushort BDS_61_T_CNT_Period_15_0 = 0x0328;    // --RD -- BDS_61_T_CNT(7:0) & BDS_61_T_Period(7:0)
    private const ushort BDS_62_Old_CNT_Period_15_0 = 0x0329;  // --RD -- BDS_62_Old_CNT(7:0) & BDS_62_Old_Period(7:0)
    private const ushort BDS_62_New_CNT_Period_15_0 = 0x032A;  // --RD -- BDS_62_New_CNT(7:0) & BDS_62_New_Period(7:0)
    private const ushort BDS_65_Air_CNT_Period_15_0 = 0x032B;  // --RD -- BDS_65_Air_CNT(7:0) & BDS_65_Air_Period(7:0)
    private const ushort BDS_65_Sur_CNT_Period_15_0 = 0x032C;  // --RD -- BDS_65_Sur_CNT(7:0) & BDS_65_Sur_Period(7:0)
    private const ushort DF11_SKW_CNT_Period_15_0 = 0x032D;    // --RD -- DF11_SKW_CNT(7:0) & DF11_SKW_Period(7:0)
    private const ushort DF_RX_CNT = 0x032E;                   // --RD -- DFxx_CNT(15:0)
    private const ushort ModeSExpectedIcao_23_16 = 0x032F;     // --WR -- expected ICAO[23:16] for FPGA timing filter
    private const ushort ModeSExpectedIcao_15_0 = 0x0330;      // --WR -- expected ICAO[15:0] for FPGA timing filter
    // private const ushort ModeAcWindowOffset_15_0 = 0x0331;      // --WR -- Window Offset for Mode A/C [15:0]
    private const ushort ModeSWindowOffset_15_0 = 0x0331;       // --WR -- Window Offset for Mode A/C [15:0]
    
    private const ushort PulseSWidthAndSpacing = 0x0332;
    
    private const ushort RatioAmpDbA_15_0 = 0x0333;
    private const ushort RatioAmpDbC_15_0 = 0x0334;
    private const ushort RatioAmpDbS_15_0 = 0x0335;

    
    private static readonly ushort[] ModeAcSnapshotRegisters =
    [
        ModeAResp_15_0_InternAddr, ModeCResp_15_0_InternAddr, ReplyRatio_A_15_8_C_7_0_InternAddr,
        Width_A_F1_15_8_F2_7_0, Width_C_F1_15_8_F2_7_0, F1_F2_Spacing_A_15_8_C_7_0,
        Reply_Delay_A_15_0, Reply_Jitter_A_15_0, Reply_Delay_C_15_0, Reply_Jitter_C_15_0, ModeAcFreqOffset_15_0,
        RatioAmpDbA_15_0, RatioAmpDbC_15_0
    ];

    private const ushort BDS_05_Ev_111_96 = 0x0400;  // --RD -- BDS_05_Ev
    private const ushort BDS_05_Ev_95_80 = 0x0401;   // --RD
    private const ushort BDS_05_Ev_79_64 = 0x0402;   // --RD
    private const ushort BDS_05_Ev_63_48 = 0x0403;   // --RD
    private const ushort BDS_05_Ev_47_32 = 0x0404;   // --RD
    private const ushort BDS_05_Ev_31_16 = 0x0405;   // --RD
    private const ushort BDS_05_Ev_15_0 = 0x0406;    // --RD

    private const ushort BDS_05_Odd_111_96 = 0x0407; // --RD -- BDS_05_Odd
    private const ushort BDS_05_Odd_95_80 = 0x0408;  // --RD
    private const ushort BDS_05_Odd_79_64 = 0x0409;  // --RD
    private const ushort BDS_05_Odd_63_48 = 0x040A;  // --RD
    private const ushort BDS_05_Odd_47_32 = 0x040B;  // --RD
    private const ushort BDS_05_Odd_31_16 = 0x040C;  // --RD
    private const ushort BDS_05_Odd_15_0 = 0x040D;   // --RD

    private const ushort BDS_06_Ev_111_96 = 0x040E;  // --RD -- BDS_06_Ev
    private const ushort BDS_06_Ev_95_80 = 0x040F;   // --RD
    private const ushort BDS_06_Ev_79_64 = 0x0410;   // --RD
    private const ushort BDS_06_Ev_63_48 = 0x0411;   // --RD
    private const ushort BDS_06_Ev_47_32 = 0x0412;   // --RD
    private const ushort BDS_06_Ev_31_16 = 0x0413;   // --RD
    private const ushort BDS_06_Ev_15_0 = 0x0414;    // --RD

    private const ushort BDS_06_Odd_111_96 = 0x0415; // --RD -- BDS_06_Odd
    private const ushort BDS_06_Odd_95_80 = 0x0416;  // --RD
    private const ushort BDS_06_Odd_79_64 = 0x0417;  // --RD
    private const ushort BDS_06_Odd_63_48 = 0x0418;  // --RD
    private const ushort BDS_06_Odd_47_32 = 0x0419;  // --RD
    private const ushort BDS_06_Odd_31_16 = 0x041A;  // --RD
    private const ushort BDS_06_Odd_15_0 = 0x041B;   // --RD

    private const ushort BDS_08_111_96 = 0x041C;     // --RD -- BDS_08
    private const ushort BDS_08_95_80 = 0x041D;      // --RD
    private const ushort BDS_08_79_64 = 0x041E;      // --RD
    private const ushort BDS_08_63_48 = 0x041F;      // --RD
    private const ushort BDS_08_47_32 = 0x0420;      // --RD
    private const ushort BDS_08_31_16 = 0x0421;      // --RD
    private const ushort BDS_08_15_0 = 0x0422;       // --RD

    private const ushort BDS_09_Vel_111_96 = 0x0423; // --RD -- BDS_09_VEL
    private const ushort BDS_09_Vel_95_80 = 0x0424;  // --RD
    private const ushort BDS_09_Vel_79_64 = 0x0425;  // --RD
    private const ushort BDS_09_Vel_63_48 = 0x0426;  // --RD
    private const ushort BDS_09_Vel_47_32 = 0x0427;  // --RD
    private const ushort BDS_09_Vel_31_16 = 0x0428;  // --RD
    private const ushort BDS_09_Vel_15_0 = 0x0429;   // --RD

    private const ushort BDS_09_Air_111_96 = 0x042A; // --RD -- BDS_09_AIR
    private const ushort BDS_09_Air_95_80 = 0x042B;  // --RD
    private const ushort BDS_09_Air_79_64 = 0x042C;  // --RD
    private const ushort BDS_09_Air_63_48 = 0x042D;  // --RD
    private const ushort BDS_09_Air_47_32 = 0x042E;  // --RD
    private const ushort BDS_09_Air_31_16 = 0x042F;  // --RD
    private const ushort BDS_09_Air_15_0 = 0x0430;   // --RD

    private const ushort BDS_0A_111_96 = 0x0431;     // --RD -- BDS_0A
    private const ushort BDS_0A_95_80 = 0x0432;      // --RD
    private const ushort BDS_0A_79_64 = 0x0433;      // --RD
    private const ushort BDS_0A_63_48 = 0x0434;      // --RD
    private const ushort BDS_0A_47_32 = 0x0435;      // --RD
    private const ushort BDS_0A_31_16 = 0x0436;      // --RD
    private const ushort BDS_0A_15_0 = 0x0437;       // --RD

    private const ushort BDS_61_E_111_96 = 0x0438;   // --RD -- BDS_61_E
    private const ushort BDS_61_E_95_80 = 0x0439;    // --RD
    private const ushort BDS_61_E_79_64 = 0x043A;    // --RD
    private const ushort BDS_61_E_63_48 = 0x043B;    // --RD
    private const ushort BDS_61_E_47_32 = 0x043C;    // --RD
    private const ushort BDS_61_E_31_16 = 0x043D;    // --RD
    private const ushort BDS_61_E_15_0 = 0x043E;     // --RD

    private const ushort BDS_61_T_111_96 = 0x043F;   // --RD -- BDS_61_T
    private const ushort BDS_61_T_95_80 = 0x0440;    // --RD
    private const ushort BDS_61_T_79_64 = 0x0441;    // --RD
    private const ushort BDS_61_T_63_48 = 0x0442;    // --RD
    private const ushort BDS_61_T_47_32 = 0x0443;    // --RD
    private const ushort BDS_61_T_31_16 = 0x0444;    // --RD
    private const ushort BDS_61_T_15_0 = 0x0445;     // --RD

    private const ushort BDS_62_Old_111_96 = 0x0446; // --RD -- BDS_62_Old
    private const ushort BDS_62_Old_95_80 = 0x0447;  // --RD
    private const ushort BDS_62_Old_79_64 = 0x0448;  // --RD
    private const ushort BDS_62_Old_63_48 = 0x0449;  // --RD
    private const ushort BDS_62_Old_47_32 = 0x044A;  // --RD
    private const ushort BDS_62_Old_31_16 = 0x044B;  // --RD
    private const ushort BDS_62_Old_15_0 = 0x044C;   // --RD

    private const ushort BDS_62_New_111_96 = 0x044D; // --RD -- BDS_62_New
    private const ushort BDS_62_New_95_80 = 0x044E;  // --RD
    private const ushort BDS_62_New_79_64 = 0x044F;  // --RD
    private const ushort BDS_62_New_63_48 = 0x0450;  // --RD
    private const ushort BDS_62_New_47_32 = 0x0451;  // --RD
    private const ushort BDS_62_New_31_16 = 0x0452;  // --RD
    private const ushort BDS_62_New_15_0 = 0x0453;   // --RD

    private const ushort BDS_65_Air_111_96 = 0x0454; // --RD -- BDS_65_Air
    private const ushort BDS_65_Air_95_80 = 0x0455;  // --RD
    private const ushort BDS_65_Air_79_64 = 0x0456;  // --RD
    private const ushort BDS_65_Air_63_48 = 0x0457;  // --RD
    private const ushort BDS_65_Air_47_32 = 0x0458;  // --RD
    private const ushort BDS_65_Air_31_16 = 0x0459;  // --RD
    private const ushort BDS_65_Air_15_0 = 0x045A;   // --RD

    private const ushort BDS_65_Sur_111_96 = 0x045B; // --RD -- BDS_65_Sur
    private const ushort BDS_65_Sur_95_80 = 0x045C;  // --RD
    private const ushort BDS_65_Sur_79_64 = 0x045D;  // --RD
    private const ushort BDS_65_Sur_63_48 = 0x045E;  // --RD
    private const ushort BDS_65_Sur_47_32 = 0x045F;  // --RD
    private const ushort BDS_65_Sur_31_16 = 0x0460;  // --RD
    private const ushort BDS_65_Sur_15_0 = 0x0461;   // --RD

    private const ushort DF11_SKW_55_40 = 0x0462;    // --RD -- DF11_SKW
    private const ushort DF11_SKW_39_24 = 0x0463;    // --RD
    private const ushort DF11_SKW_23_8  = 0x0464;    // --RD
    private const ushort DF11_SKW_7_0   = 0x0465;    // --RD
    
    
    
    
    public LimeSdrIfr6000Device(string deviceId, LimeSdrDeviceConfig config,
        Ifr6000MeasurementProfile measurementProfile, ILogger? logger = null)
        : base(ValidateConfiguration(deviceId, config, measurementProfile), logger)
    {
        _config = config;
        MeasurementProfile = measurementProfile;
        _logger = logger ?? NullLogger.Instance;
    }

    public Ifr6000MeasurementProfile MeasurementProfile { get; }

    internal LimeSdrIfr6000Device(TaskFactory taskFactory, ILmsRegisterEditor registerEditor)
        : base(taskFactory, registerEditor)
    {
        _config = new LimeSdrDeviceConfig();
        MeasurementProfile = new Ifr6000MeasurementProfile();
        _logger = NullLogger.Instance;
    }

    private static string ValidateConfiguration(string deviceId, LimeSdrDeviceConfig config,
        Ifr6000MeasurementProfile measurementProfile)
    {
        // Reject invalid profiles before the base constructor opens a native device.
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(measurementProfile);
        measurementProfile.Validate();
        return deviceId;
    }


    protected override CustomWorkMode InternalGetMode()
    {
        return CustomWorkMode.Ifr6000;
    }

    public Task<bool> IsTurnOn()
    {
        return IsModeEnabled(DisposeCancel);
    }

    public async Task TurnOn()
    {
        await TurnOnMode(DisposeCancel);
        await Task.Delay(500, DisposeCancel).ConfigureAwait(false);
    }

    public Task TurnOff()
    {
        return TurnOffMode(DisposeCancel);
    }

    public async Task RfRelaySelectOutput(bool isTx)
    {
        var value = isTx ? !_config.RfRelayRxIsHigh : _config.RfRelayRxIsHigh;
        _logger?.ZLogDebug($"Setting RF relay to {(isTx ? "TX" : "RX")} (GPIO[{_config.RfRelayGpio}]={value})");
        var arr = new byte[1] ;
        await ReadGpioDirection(arr, DisposeCancel);
        var dir = arr[0];
        await ReadGpio(arr, DisposeCancel);
        var gpio = arr[0];
        var dirMask = (byte)(1 << _config.RfRelayGpio);
        arr[0] = (byte)(dir | dirMask);
        await WriteGpioDirection(arr, DisposeCancel);
        
        if (value)
        {
            arr[0] = (byte)(gpio | dirMask);
        }
        else
        {
            arr[0] = (byte)(gpio & ~dirMask);
        }
        await WriteGpio(arr, DisposeCancel);
    }

    private Task TurnOnOffMode(bool isOn, ushort modeMask)
    {
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, ModeA_C_Control);
            if (isOn)
            {
                reg &= unchecked((ushort)~modeMask);
            }
            else
            {
                reg |= modeMask;
            }
            WriteCustomRegister(edit, ModeA_C_Control, reg);
        }, DisposeCancel);
    }

    public Task TurnOnOffAllModes(bool isOn)
    {
        return TurnOnOffMode(isOn, 0x1C00);
    }

    public Task TurnOnOffModeA(bool isOn)
    {
        return TurnOnOffMode(isOn, 0x400);
    }

    public Task TurnOnOffModeC(bool isOn)
    {
        return TurnOnOffMode(isOn, 0x800);
    }

    public Task TurnOnOffModeS(bool isOn)
    {
        const ushort modeMask = 0x1000;
        
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, ModeS_Control);

            // If the command is to turn off,
            // but either mode A or mode C is active (0x400 - Mode A or 0x800 - Mode C),
            // and an inter-mode request is enabled for at least one of them (0xC0): exit.
            if (!isOn && ((reg & 0x400) == 0 || (reg & 0x800) == 0) && (reg & 0xC0) != 0) return;

            if (isOn)
            {
                reg &= unchecked((ushort)~modeMask);
            }
            else
            {
                reg |= modeMask;
            }
            if ((reg & 0xC0) != 0) return;
            WriteCustomRegister(edit, ModeS_Control, reg);
        }, DisposeCancel);
    }

    private Task ResetStatistics(ushort modeMask)
    {
        var cancel = DisposeCancel;
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, ModeA_C_Control);
            reg ^= modeMask;
            WriteCustomRegister(edit, ModeA_C_Control, reg);
            // Keep both reset edges on the device thread without yielding its queue.
            Thread.Sleep(10);
            cancel.ThrowIfCancellationRequested();
            reg ^= modeMask;
            WriteCustomRegister(edit, ModeA_C_Control, reg);
        }, cancel);
    }
    
    public Task ResetAllStatistics()
    {
        return ResetStatistics(0x1C00);
    }

    public Task ResetModeAStatistics()
    {
        return ResetStatistics(0x400);
    }

    public Task ResetModeCStatistics()
    {
        return ResetStatistics(0x800);
    }

    public Task ResetModeSStatistics()
    {
        return ResetStatistics(0x1000);
    }

    public Task WriteDelayOffsetModeAC(double offset)
    {
        _delayOffsetAc = offset;
        return Task.CompletedTask;
        
        var tacts = (int)Math.Round(offset * 40);
        if (tacts > short.MaxValue) tacts = short.MaxValue;
        if (tacts < short.MinValue) tacts = short.MinValue;
        var del = (ushort)tacts;
        // return WriteCustomRegister(DelayOffsetAC_15_0_InternAddr, del, DisposeCancel);
        
    }

    public async Task<(float ModeA, float ModeC)> ReadReplyRatioModeAC()
    {
        var rRatio = await ReadCustomRegister(ReplyRatio_A_15_8_C_7_0_InternAddr, DisposeCancel).ConfigureAwait(false);
        return (ModeA: MeasurementProfile.ToReplyRatioPercent(rRatio >> 8),
            ModeC: MeasurementProfile.ToReplyRatioPercent(rRatio & 0xFF));
    }

    public Task<double> ReadModeAcFrequencyMHz() =>
        Ifr6000RfMeasurements.ReadFrequencyMHzAsync(this, ModeAcFreqOffset_15_0, DisposeCancel);

    public Task<double> ReadModeAPulseVariationDb() =>
        Ifr6000RfMeasurements.ReadPulseVariationDbAsync(this, RatioAmpDbA_15_0, DisposeCancel);

    public Task<double> ReadModeCPulseVariationDb() =>
        Ifr6000RfMeasurements.ReadPulseVariationDbAsync(this, RatioAmpDbC_15_0, DisposeCancel);

    public async Task<Ifr6000ModeAcSnapshot> ReadModeAcSnapshot(CancellationToken cancel = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, DisposeCancel);
        var readCancel = linked.Token;
        var startedAt = Environment.TickCount64;
        
        // Include frequency and both Q12.4 amplitude ratios in the A/C frame.
        // The host lock protects register selection, not the acquisition generation.
        var words = await ReadCustomRegistersFrame(ModeAcSnapshotRegisters, readCancel).ConfigureAwait(false);
        readCancel.ThrowIfCancellationRequested();
        var raw = string.Join(" ", Array.ConvertAll(words, word => word.ToString("X4")));
        _logger.ZLogDebug($"A/C snapshot coherent=False raw={raw} reason=legacy elapsedMs={Environment.TickCount64 - startedAt} generation=none");
        return Ifr6000ModeAcSnapshot.DecodeLegacy(words, _delayOffsetAc, MeasurementProfile);
    }

    public Task WriteP1P3SpacingOffset(float modeAOffset, float modeCOffset)
    {
        var aOffset = (int)Math.Round(modeAOffset * 40);
        var cOffset = (int)Math.Round(modeCOffset * 40);
        if (aOffset > sbyte.MaxValue) aOffset = sbyte.MaxValue;
        if (aOffset < sbyte.MinValue) aOffset = sbyte.MinValue;
        if (cOffset > sbyte.MaxValue) cOffset = sbyte.MaxValue;
        if (cOffset < sbyte.MinValue) cOffset = sbyte.MinValue;

        var reg = (ushort)((byte)cOffset | (byte)aOffset << 8);
        return WriteCustomRegister(P1_P3_SpacingOffset_A_15_8_C_7_0_InternAddr, reg,  DisposeCancel);
    }

    public Task WriteModeACControl(bool modeAP2SlsPulseEn, bool modeCP2SlsPulseEn, bool modeAP2SlsPulseAtt,
        bool modeCP2SlsPulseAtt, bool allCallModeAC_A, bool allCallModeAC_C, bool allCallModeS_A, bool allCallModeS_C)
    {
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, ModeA_C_Control);
            if (modeAP2SlsPulseEn)
            {
                reg |= 0x1;
            }
            else
            {
                reg &= unchecked((ushort)~0x1);
            }

            if (modeCP2SlsPulseEn)
            {
                reg |= 0x2;
            }
            else
            {
                reg &= unchecked((ushort)~0x2);
            }

            if (modeAP2SlsPulseAtt)
            {
                reg |= 0x4;
            }
            else
            {
                reg &= unchecked((ushort)~0x4);
            }

            if (modeCP2SlsPulseAtt)
            {
                reg |= 0x8;
            }
            else
            {
                reg &= unchecked((ushort)~0x8);
            }

            if (allCallModeAC_A)
            {
                reg |= 0x10;
            }
            else
            {
                reg &= unchecked((ushort)~0x10);
            }

            if (allCallModeAC_C)
            {
                reg |= 0x20;
            }
            else
            {
                reg &= unchecked((ushort)~0x20);
            }

            if (allCallModeS_A)
            {
                reg |= 0x40;
                // Turn on Mode A and Mode S
                reg &= unchecked((ushort)~0x400);
                reg &= unchecked((ushort)~0x1000);
            }
            else
            {
                reg &= unchecked((ushort)~0x40);
            }

            if (allCallModeS_C)
            {
                reg |= 0x80;
                // Turn on Mode C and Mode S
                reg &= unchecked((ushort)~0x800);
                reg &= unchecked((ushort)~0x1000);
            }
            else
            {
                reg &= unchecked((ushort)~0x80);
            }
            WriteCustomRegister(edit, ModeA_C_Control, reg);
        }, DisposeCancel);
    }

    // public Task SetModeAcWindowOffset(double offsetUs)
    // {
    //     if (offsetUs < -3.0) offsetUs = -3.0;
    //     if (offsetUs > 256.0) offsetUs = 256.0;
    //     var reg = (ushort)(short)(offsetUs * 40);
    //     return WriteCustomRegister(ModeAcWindowOffset_15_0, reg, DisposeCancel);
    // }

    public Task WriteDelayOffsetModeS(double offset)
    {
        _delayOffsetS = offset;
        return Task.CompletedTask;
    }

    public Task<double> ReadModeSFrequencyMHz() =>
        Ifr6000RfMeasurements.ReadFrequencyMHzAsync(this, ModeSFreqOffset_15_0, DisposeCancel);

    public Task<double> ReadModeSPulseVariationDb() =>
        Ifr6000RfMeasurements.ReadPulseVariationDbAsync(this, RatioAmpDbS_15_0, DisposeCancel);

    public Task WriteModeSControl(bool modeSP5SlsPulseEn, bool modeSP5SlsPulseAtt)
    {
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, ModeS_Control);
            if (modeSP5SlsPulseEn)
            {
                reg |= 0x100;
            }
            else
            {
                reg &= unchecked((ushort)~0x100);
            }
            if (modeSP5SlsPulseAtt)
            {
                reg |= 0x200;
            }
            else
            {
                reg &= unchecked((ushort)~0x200);
            }
            WriteCustomRegister(edit, ModeS_Control, reg);
        }, DisposeCancel);
    }

    public Task ResetAdsBStatistics()
    {
        var cancel = DisposeCancel;
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, AdsB_Control);
            const ushort mask = 0x2000;
            if ((reg & mask) == 0) // DF17
            {
                reg |= mask;
                WriteCustomRegister(edit, AdsB_Control, reg);
                reg &= unchecked((ushort)~mask);
            }
            else // DF18
            {
                reg ^= mask;
                WriteCustomRegister(edit, AdsB_Control, reg);
                reg ^= mask;
            }
            Thread.Sleep(10);
            cancel.ThrowIfCancellationRequested();
            WriteCustomRegister(edit, AdsB_Control, reg);
        }, cancel);
    }

    public Task SwitchDf17Df18(bool isDf17)
    {
        var cancel = DisposeCancel;
        return AtomicEditRegister(edit =>
        {
            var reg = ReadCustomRegister(edit, AdsB_Control);
            const ushort mask = 0x2000;
            if (isDf17)
            {
                if ((reg & mask) == 0) // before DF17 => reset statistics
                {
                    reg |= mask;
                    WriteCustomRegister(edit, AdsB_Control, reg);
                }
                reg &= unchecked((ushort)~0x2000);
            }
            else
            {
                if ((reg & mask) != 0) // before DF18 => reset statistics
                {
                    reg ^= mask;
                    WriteCustomRegister(edit, AdsB_Control, reg);
                }
                reg |= 0x2000;
            }

            Thread.Sleep(10);
            cancel.ThrowIfCancellationRequested();
            WriteCustomRegister(edit, AdsB_Control, reg);
        }, cancel);
    }

    public async Task<float> ReadModeSReplyDelay()
    {
        var reg = /* 5120 */ + (short)await ReadCustomRegister(ReplyDelayS, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f + (float)_delayOffsetS;
    }

    public async Task<float> ReadModeSReplyJitter()
    {
        var reg = await ReadCustomRegister(ReplyJitterS, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f;
    }

    public async Task<(bool Width, bool Spacing)> ReadModeSReplyWidthAndSpacing()
    {
        var reg = await ReadCustomRegister(PulseSWidthAndSpacing, DisposeCancel).ConfigureAwait(false);
        return (Width: (reg & 0x0001) != 0, Spacing: (reg & 0x0002) != 0);
    }

    public Task SetModeSWindowOffset(double offsetUs)
    {
        if (offsetUs < -128.0) offsetUs = -128.0;
        if (offsetUs > 256.0) offsetUs = 256.0;
        var reg = (ushort)(short)Math.Round(offsetUs * 40);
        return WriteCustomRegister(ModeSWindowOffset_15_0, reg, DisposeCancel);
    }

    public async Task<(float F1, float F2)> ReadModeAPulseWidth()
    {
        var reg = await ReadCustomRegister(Width_A_F1_15_8_F2_7_0, DisposeCancel).ConfigureAwait(false);
        var f1 = (reg >> 8) * 0.025f;
        var f2 = (reg & 0xFF) * 0.025f;
        return (f1, f2);
    }

    public async Task<(float F1, float F2)> ReadModeCPulseWidth()
    {
        var reg = await ReadCustomRegister(Width_C_F1_15_8_F2_7_0, DisposeCancel).ConfigureAwait(false);
        var f1 = (reg >> 8) * 0.025f;
        var f2 = (reg & 0xFF) * 0.025f;
        return (f1, f2);
    }

    public async Task<(float ModeA, float ModeC)> ReadModeACPulseSpacing()
    {
        var reg = await ReadCustomRegister(F1_F2_Spacing_A_15_8_C_7_0, DisposeCancel).ConfigureAwait(false);
        var a = 20.3f + (sbyte)(reg >> 8) * 0.025f;
        var c = 20.3f + (sbyte)(reg & 0xFF) * 0.025f;
        return (a, c);
    }

    public async Task<float> ReadModeAReplyDelay()
    {
        var reg = /* 120 */ + (short)await ReadCustomRegister(Reply_Delay_A_15_0, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f + (float)_delayOffsetAc;
    }
    
    public async Task<float> ReadModeCReplyDelay()
    {
        var reg = /* 120 */ + (short)await ReadCustomRegister(Reply_Delay_C_15_0, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f + (float)_delayOffsetAc;
    }

    public async Task<float> ReadModeAReplyJitter()
    {
        var reg = await ReadCustomRegister(Reply_Jitter_A_15_0, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f;
    }
    
    public async Task<float> ReadModeCReplyJitter()
    {
        var reg = await ReadCustomRegister(Reply_Jitter_C_15_0, DisposeCancel).ConfigureAwait(false);
        return reg * 0.025f;
    }

    public async Task<(string Squawk, bool Spi)> ReadModeASquawkCode()
    {
        var code = await ReadCustomRegister(ModeAResp_15_0_InternAddr, DisposeCancel).ConfigureAwait(false);
        return ModeAcReplyDecoder.DecodeSquawk(code);
    }

    public async Task<int> ReadModeCAltitude()
    {
        var code = await ReadCustomRegister(ModeCResp_15_0_InternAddr, DisposeCancel).ConfigureAwait(false);
        return ModeAcReplyDecoder.DecodeAltitude(code) ?? 0;
    }

    public async Task<bool> WriteUfMessage(ModeSUFormatBase msg)
    {
        await _dfRequestLock.WaitAsync(DisposeCancel).ConfigureAwait(false);
        try
        {
            return await InternalWriteUfMessage(msg).ConfigureAwait(false);
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }
    private async Task<bool> InternalWriteUfMessage(ModeSUFormatBase msg)
    {
        try
        {
            // A broadcast UF11 destination must not replace the receive filter.
            if (msg is not ModeSUF11 || msg.IcaoAddress != ModeSBroadcastIcao)
            {
                await UpdateModeSExpectedIcao(msg.IcaoAddress).ConfigureAwait(false);
            }
            await WriteUfFrame(CreateUfFrame(msg)).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
        
    }

    private async Task<(bool Success, ushort CounterBefore)> InternalWriteUfMessageWithCounterSnapshot(ModeSUFormatBase msg)
    {
        try
        {
            if (msg is not ModeSUF11 || msg.IcaoAddress != ModeSBroadcastIcao)
            {
                await UpdateModeSExpectedIcao(msg.IcaoAddress).ConfigureAwait(false);
            }
            var buffer = CreateUfBuffer(msg);
            var frame = CreateUfFrame(buffer);
            await WriteUfFrame(frame).ConfigureAwait(false);

            await Task.Delay(UfSwitchSettleDelayMs, DisposeCancel).ConfigureAwait(false);
            var counterBefore = await ReadCustomRegister(DF_RX_CNT, DisposeCancel).ConfigureAwait(false);
            _logger.ZLogDebug(
                $"Mode S UF applied uf={msg.FormatId} raw={Convert.ToHexString(buffer.AsSpan(0, msg.GetByteSize()))} settle={UfSwitchSettleDelayMs}ms dfCnt={counterBefore}"
            );
            return (true, counterBefore);
        }
        catch (Exception)
        {
            return (false, 0);
        }
    }

    private Task WriteUfFrame(ValueTuple<ushort, ushort>[] frame)
    {
        return WriteCustomRegistersFrame(frame, DisposeCancel);
    }

    private static byte[] CreateUfBuffer(ModeSUFormatBase msg)
    {
        var buffer = new byte[14];
        var span = new Span<byte>(buffer);
        msg.Serialize(ref span);
        return buffer;
    }

    private static ValueTuple<ushort, ushort>[] CreateUfFrame(ModeSUFormatBase msg)
    {
        return CreateUfFrame(CreateUfBuffer(msg));
    }

    private static ValueTuple<ushort, ushort>[] CreateUfFrame(byte[] buffer)
    {
        var frame = new ValueTuple<ushort, ushort>[7];
        frame[0] = new ValueTuple<ushort, ushort>(UF_TX_111_96, (ushort)((buffer[0] << 8) | buffer[1]));
        frame[1] = new ValueTuple<ushort, ushort>(UF_TX_95_80, (ushort)((buffer[2] << 8) | buffer[3]));
        frame[2] = new ValueTuple<ushort, ushort>(UF_TX_79_64, (ushort)((buffer[4] << 8) | buffer[5]));
        frame[3] = new ValueTuple<ushort, ushort>(UF_TX_63_48, (ushort)((buffer[6] << 8) | buffer[7]));
        frame[4] = new ValueTuple<ushort, ushort>(UF_TX_47_32, (ushort)((buffer[8] << 8) | buffer[9]));
        frame[5] = new ValueTuple<ushort, ushort>(UF_TX_31_16, (ushort)((buffer[10] << 8) | buffer[11]));
        frame[6] = new ValueTuple<ushort, ushort>(UF_TX_15_0, (ushort)((buffer[12] << 8) | buffer[13]));
        return frame;
    }

    public async Task<ModeSDFormatBase?> ReadDfMessage(Func<ModeSDFormatBase> factory,
        int attempts = ILimeSdrIfr6000Device.DefaultDfReadAttempts)
    {
        await _dfRequestLock.WaitAsync(DisposeCancel).ConfigureAwait(false);
        try
        {
            return await InternalReadDfMessage(factory, attempts: attempts).ConfigureAwait(false);
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }

    private async Task<T?> InternalReadDfMessage<T>(Func<T> factory, int timeoutMs = DefaultDfResponseTimeoutMs,
        int pollIntervalMs = DefaultDfPollIntervalMs, ushort? counterBefore = null, Func<T, bool>? isValid = null,
        int? attempts = null)
        where T : ModeSDFormatBase
    {
        var length = factory().GetByteSize();
        var dfRegisterCount = length % 2 == 0 ? length / 2 : (length / 2) + 1;
        var addrFrame = new ushort[dfRegisterCount + 2];
        addrFrame[0] = DF_RX_CNT;
        for (var i = 0; i < dfRegisterCount; i++)
        {
            addrFrame[i + 1] = (ushort)(DF_RX_111_96 + i);
        }
        addrFrame[^1] = DF_RX_CNT;

        var budget = new Ifr6000DfReadBudget(Environment.TickCount64, timeoutMs, attempts);
        var lastCounter = counterBefore;
        while (budget.TryBeginRead(Environment.TickCount64))
        {
            try
            {
                if (pollIntervalMs > 0)
                {
                    await Task.Delay(pollIntervalMs, DisposeCancel).ConfigureAwait(false);
                }

                var valueFrame = await ReadCustomRegistersFrame(addrFrame, DisposeCancel).ConfigureAwait(false);
                var counterAtStart = valueFrame[0];
                var counterAtEnd = valueFrame[^1];
                _logger.ZLogDebug(
                    $"Mode S DF read attempt={budget.ReadsStarted} dfCnt={counterAtStart}->{counterAtEnd} baseline={lastCounter} raw={Convert.ToHexString(ConvertRegisterFrameToBytes(valueFrame.AsSpan(1, dfRegisterCount).ToArray(), length))}"
                );
                if (counterAtStart != counterAtEnd)
                {
                    _logger.ZLogDebug(
                        $"Mode S DF torn snapshot dfCnt={counterAtStart}->{counterAtEnd}; retry"
                    );
                    continue;
                }
                if (lastCounter.HasValue && counterAtEnd == lastCounter.Value)
                {
                    continue;
                }

                var dfFrame = valueFrame.AsSpan(1, dfRegisterCount).ToArray();
                var buffer = ConvertRegisterFrameToBytes(dfFrame, length);
                lastCounter = counterAtEnd;
                _logger.ZLogDebug(
                    $"Mode S DF snapshot dfCnt={counterAtEnd} raw={Convert.ToHexString(buffer)}"
                );
                var span = new ReadOnlySpan<byte>(buffer);
                var msg = factory();
                msg.Deserialize(ref span);
                var valid = isValid == null || isValid(msg);
                _logger.ZLogDebug(
                    $"Mode S DF received dfCnt={counterAtEnd} df={msg.FormatId} icao={msg.IcaoAddress:X6} valid={valid} bdsType={msg.Bds?.GetType().Name ?? "null"} raw={Convert.ToHexString(buffer)}"
                );
                if (valid)
                {
                    // Discovery must not adopt a reserved address as an aircraft identity.
                    // Explicit filter writes and selective requests allow every 24-bit value.
                    if (msg.IcaoAddress is > 0 and < ModeSBroadcastIcao)
                    {
                        await UpdateModeSExpectedIcao(msg.IcaoAddress).ConfigureAwait(false);
                    }
                    return msg;
                }
            }
            catch (InvalidDataException)
            {
                // ignore
            }
            catch (FormatException)
            {
                // ignore
            }
        }

        return null;
    }

    public async Task UpdateModeSExpectedIcao(uint icao)
    {
        if (icao > ModeSBroadcastIcao ||
            _modeSExpectedIcao == icao)
        {
            return;
        }

        var frame = new ValueTuple<ushort, ushort>[]
        {
            new(ModeSExpectedIcao_23_16, (ushort)((icao >> 16) & 0xFF)),
            new(ModeSExpectedIcao_15_0, (ushort)(icao & 0xFFFF)),
        };
        await WriteCustomRegistersFrame(frame, DisposeCancel).ConfigureAwait(false);
        _modeSExpectedIcao = icao;
        _logger.ZLogInformation($"Mode S timing filter ICAO updated icao={icao:X6}");
    }

    public async Task<ModeSDFormatBase?> ReadDfMessage(ModeSUFormatBase reqMsg, Func<ModeSDFormatBase> respFactory,
        int attempts = ILimeSdrIfr6000Device.DefaultDfReadAttempts)
    {
        await _dfRequestLock.WaitAsync(DisposeCancel).ConfigureAwait(false);
        try
        {
            var writeResult = await InternalWriteUfMessageWithCounterSnapshot(reqMsg).ConfigureAwait(false);
            if (!writeResult.Success)
            {
                return null;
            }

            return await InternalReadDfMessage(respFactory,
                counterBefore: writeResult.CounterBefore, attempts: attempts).ConfigureAwait(false);
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }
    
    private async Task<T?> RequestDfMessage<T>(ModeSUFormatBase reqMsg, Func<T> respFactory,
        Func<T, bool>? isValid = null, int attempts = ILimeSdrIfr6000Device.DefaultDfReadAttempts)
        where T : ModeSDFormatBase
    {
        await _dfRequestLock.WaitAsync(DisposeCancel).ConfigureAwait(false);
        try
        {
            var writeResult = await InternalWriteUfMessageWithCounterSnapshot(reqMsg).ConfigureAwait(false);
            if (!writeResult.Success)
            {
                return null;
            }

            return await InternalReadDfMessage(
                respFactory,
                counterBefore: writeResult.CounterBefore,
                isValid: msg => isValid?.Invoke(msg) != false,
                attempts: attempts).ConfigureAwait(false);
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }

    private async Task<T?> RequestDfMessage<T>(ModeSUFormatBase reqMsg, Func<T> respFactory, uint expectedIcao,
        Func<T, bool>? isValid = null, int attempts = ILimeSdrIfr6000Device.DefaultDfReadAttempts)
        where T : ModeSDFormatBase
    {
        await _dfRequestLock.WaitAsync(DisposeCancel).ConfigureAwait(false);
        try
        {
            var writeResult = await InternalWriteUfMessageWithCounterSnapshot(reqMsg).ConfigureAwait(false);
            if (!writeResult.Success)
            {
                return null;
            }

            return await InternalReadDfMessage(
                respFactory,
                counterBefore: writeResult.CounterBefore,
                isValid: msg => msg.IcaoAddress == expectedIcao && isValid?.Invoke(msg) != false,
                attempts: attempts).ConfigureAwait(false);
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }

    public async Task<(byte Counter, float Period)> ReadDf11SquitterStatistics()
    {
        var reg = await ReadCustomRegister(DF11_SKW_CNT_Period_15_0, DisposeCancel).ConfigureAwait(false);
        var cnt = (byte)(reg >> 8);
        var per = ReadSquitterPeriodSeconds(reg);
        return (Counter: cnt, Period: per);
    }

    public async Task<ExSquitterStatistics> ReadExSquitterStatistics()
    {
        var addrFrame = new ushort[14];
        for (ushort i = 0; i < addrFrame.Length; i++)
        {
            addrFrame[i] = (ushort)(BDS_05_Ev_CNT_Period_15_0 + i);
        }
        var valueFrame = await ReadCustomRegistersFrame(addrFrame, DisposeCancel).ConfigureAwait(false);

        var result = new ExSquitterStatistics
        {
            Counters =
            {
                Bds05Even = (byte)(valueFrame[0] >> 8),
                Bds05Odd = (byte)(valueFrame[1] >> 8),
                Bds06Even = (byte)(valueFrame[2] >> 8),
                Bds06Odd = (byte)(valueFrame[3] >> 8),
                Bds08 = (byte)(valueFrame[4] >> 8),
                Bds09GroundSpeed = (byte)(valueFrame[5] >> 8),
                Bds09Airspeed = (byte)(valueFrame[6] >> 8),
                Bds0A = (byte)(valueFrame[7] >> 8),
                Bds61EmergencyPriorityStatus = (byte)(valueFrame[8] >> 8),
                Bds61TcasRaBroadcast = (byte)(valueFrame[9] >> 8),
                Bds62Old = (byte)(valueFrame[10] >> 8),
                Bds62New = (byte)(valueFrame[11] >> 8),
                Bds65Airborne = (byte)(valueFrame[12] >> 8),
                Bds65Surface = (byte)(valueFrame[13] >> 8),
            },
            Periods =
            {
                Bds05Even = ReadSquitterPeriodSeconds(valueFrame[0]),
                Bds05Odd = ReadSquitterPeriodSeconds(valueFrame[1]),
                Bds06Even = ReadSquitterPeriodSeconds(valueFrame[2]),
                Bds06Odd = ReadSquitterPeriodSeconds(valueFrame[3]),
                Bds08 = ReadSquitterPeriodSeconds(valueFrame[4]),
                Bds09GroundSpeed = ReadSquitterPeriodSeconds(valueFrame[5]),
                Bds09Airspeed = ReadSquitterPeriodSeconds(valueFrame[6]),
                Bds0A = ReadSquitterPeriodSeconds(valueFrame[7]),
                Bds61EmergencyPriorityStatus = ReadSquitterPeriodSeconds(valueFrame[8]),
                Bds61TcasRaBroadcast = ReadSquitterPeriodSeconds(valueFrame[9]),
                Bds62Old = ReadSquitterPeriodSeconds(valueFrame[10]),
                Bds62New = ReadSquitterPeriodSeconds(valueFrame[11]),
                Bds65Airborne = ReadSquitterPeriodSeconds(valueFrame[12]),
                Bds65Surface = ReadSquitterPeriodSeconds(valueFrame[13]),
            }
        };
        return result;
    }

    private static float ReadSquitterPeriodSeconds(ushort value)
    {
        var period = value & 0xFF;
        return period == 0xFF ? float.PositiveInfinity : period * 0.2f;
    }

    public Task<AdsbAirbornePosition?> ReadExBds05Even()
    {
        return ReadExMessage(BDS_05_Ev_111_96, CreateAirbornePositionMessage);
    }

    public Task<AdsbAirbornePosition?> ReadExBds05Odd()
    {
        return ReadExMessage(BDS_05_Odd_111_96, CreateAirbornePositionMessage);
    }

    public Task<AdsbSurfacePosition?> ReadExBds06Even()
    {
        return ReadExMessage(BDS_06_Ev_111_96, () => new AdsbSurfacePosition());
    }

    public Task<AdsbSurfacePosition?> ReadExBds06Odd()
    {
        return ReadExMessage(BDS_06_Odd_111_96, () => new AdsbSurfacePosition());
    }

    public Task<AdsbAircraftIdentification?> ReadExBds08Id()
    {
        return ReadExMessage(BDS_08_111_96, () => new AdsbAircraftIdentification());
    }

    public Task<AdsbGroundSpeed?> ReadExBds09GroundSpeed()
    {
        return ReadExMessage(BDS_09_Vel_111_96, () => new AdsbGroundSpeed(), IsGroundSpeedMessage);
    }

    public Task<AdsbAirspeed?> ReadExBds09Airspeed()
    {
        return ReadExMessage(BDS_09_Air_111_96, () => new AdsbAirspeed(), IsAirspeedMessage);
    }

    public Task<AdsbAircraftEmergencyStatus?> ReadExBds61EmergencyPriorityStatus()
    {
        return ReadExMessage(BDS_61_E_111_96, () => new AdsbAircraftEmergencyStatus());
    }

    public Task<AdsbAircraftAcasRaBroadcast?> ReadExBds61TcasRaBroadcast()
    {
        return ReadExMessage(BDS_61_T_111_96, () => new AdsbAircraftAcasRaBroadcast());
    }

    public Task<AdsbTargetStateAndStatusInformation?> ReadExBds62Old()
    {
        return ReadExMessage(BDS_62_Old_111_96, () => new AdsbTargetStateAndStatusInformation());
    }

    public Task<AdsbTargetStateAndStatusInformation?> ReadExBds62New()
    {
        return ReadExMessage(BDS_62_New_111_96, () => new AdsbTargetStateAndStatusInformation());
    }

    public Task<AdsbAircraftOperationStatus?> ReadExBds65Airborne()
    {
        return ReadExMessage<AdsbAircraftOperationStatus>(BDS_65_Air_111_96, () => new AdsbAircraftOperationStatusV0());
    }

    public Task<AdsbAircraftOperationStatus?> ReadExBds65Surface()
    {
        return ReadExMessage<AdsbAircraftOperationStatus>(BDS_65_Sur_111_96, () => new AdsbAircraftOperationStatusV1());
    }

    private Task<T?> ReadExMessage<T>(ushort startAddress, Func<T> factory)
        where T : AdsbExtendedSquitterBase
    {
        return ReadExMessage(startAddress, _ => factory());
    }

    private Task<T?> ReadExMessage<T>(ushort startAddress, Func<T> factory, Func<T, bool> isValid)
        where T : AdsbExtendedSquitterBase
    {
        return ReadExMessage(startAddress, _ => factory(), isValid);
    }

    private async Task<T?> ReadExMessage<T>(ushort startAddress, Func<byte[], T?> factory, Func<T, bool>? isValid = null)
        where T : AdsbExtendedSquitterBase
    {
        var addrFrame = new ushort[7];
        for (ushort i = 0; i < addrFrame.Length; i++)
        {
            addrFrame[i] = (ushort)(startAddress + i);
        }

        var valueFrame = await ReadCustomRegistersFrame(addrFrame, DisposeCancel).ConfigureAwait(false);
        var buffer = ConvertRegisterFrameToBytes(valueFrame, addrFrame.Length * 2);

        var span = new ReadOnlySpan<byte>(buffer);
        try
        {
            var msg = factory(buffer);
            if (msg == null)
            {
                return null;
            }

            msg.Deserialize(ref span);
            return isValid == null || isValid(msg) ? msg : null;
        }
        catch (Exception)
        {
            // ignored
        }

        return null;
    }

    private static AdsbAirbornePosition? CreateAirbornePositionMessage(byte[] buffer)
    {
        var span = new ReadOnlySpan<byte>(buffer);
        return TransponderHelper.GetMessageType(span) switch
        {
            AdsbMessageTypeEnum.AirborneBarometricPosition => new AdsbAirbornePositionWithBaroAlt(),
            AdsbMessageTypeEnum.AirborneGnssPosition => new AdsbAirbornePositionWithGnssAlt(),
            _ => null
        };
    }

    private static bool IsGroundSpeedMessage(AdsbGroundSpeed msg)
    {
        return msg.SubType is VelocitySubTypeEnum.SubType1 or VelocitySubTypeEnum.SubType2;
    }

    private static bool IsAirspeedMessage(AdsbAirspeed msg)
    {
        return msg.SubType is VelocitySubTypeEnum.SubType3 or VelocitySubTypeEnum.SubType4;
    }
    
    public Task<ModeSDF11?> ReadDf11Squitter()
    {
        return ReadDf11SquitterSnapshot(null, DisposeCancel);
    }

    public Task<ModeSDF11?> ReadDf11Squitter(byte counterBefore, CancellationToken cancel = default)
    {
        return ReadDf11SquitterSnapshot(counterBefore, cancel);
    }

    private async Task<ModeSDF11?> ReadDf11SquitterSnapshot(byte? counterBefore, CancellationToken cancel)
    {
        // A fresh shared-slot DF11 can arrive only at the next squitter (about 1.2 s).
        // Allow acquisition/read margin without accepting the unchanged baseline frame.
        var timeoutMs = counterBefore.HasValue ? 2500 : 1000;
        using var linkedCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel, DisposeCancel);
        var readCancel = linkedCancel.Token;
        await _dfRequestLock.WaitAsync(readCancel).ConfigureAwait(false);
        try
        {
            var startedAt = Environment.TickCount64;
            do
            {
                readCancel.ThrowIfCancellationRequested();
                var samples = new ushort[Ifr6000Df11Snapshot.SampleLength * 2];
                await AtomicEditRegister(edit =>
                {
                    // HOLD_FRAME can interrupt the FPGA RAM writer. Read live samples instead.
                    for (var sample = 0; sample < 2; sample++)
                    {
                        var offset = sample * Ifr6000Df11Snapshot.SampleLength;
                        readCancel.ThrowIfCancellationRequested();
                        samples[offset] = ReadCustomRegister(edit, DF11_SKW_CNT_Period_15_0);
                        for (var word = 0; word < 4; word++)
                        {
                            readCancel.ThrowIfCancellationRequested();
                            samples[offset + word + 1] = ReadCustomRegister(edit, (ushort)(DF11_SKW_55_40 + word));
                        }
                        samples[offset + 5] = ReadCustomRegister(edit, DF11_SKW_CNT_Period_15_0);
                    }
                }, readCancel).ConfigureAwait(false);
                readCancel.ThrowIfCancellationRequested();

                var first = samples.AsSpan(0, Ifr6000Df11Snapshot.SampleLength);
                var second = samples.AsSpan(Ifr6000Df11Snapshot.SampleLength);
                var accepted = Ifr6000Df11Snapshot.TryDecode(first, second, counterBefore, out var message, out var reason);
                var raw = ConvertRegisterFrameToBytes(first.Slice(1, 4).ToArray(), 7);
                var confirmRaw = ConvertRegisterFrameToBytes(second.Slice(1, 4).ToArray(), 7);
                var residual = ModeSHelper.CalcCrc24(raw, 4) ^ (uint)((raw[4] << 16) | (raw[5] << 8) | raw[6]);
                _logger.ZLogDebug(
                    $"DF11 shared snapshot accepted={accepted} baseline={counterBefore?.ToString() ?? "none"} counter={first[0] >> 8}->{first[5] >> 8}/{second[0] >> 8}->{second[5] >> 8} raw={Convert.ToHexString(raw)} confirmRaw={Convert.ToHexString(confirmRaw)} crcResidual={residual:X6} icao={message?.IcaoAddress ?? 0:X6} ic={message?.IC} cl={message?.CL} reason={reason} elapsedMs={Environment.TickCount64 - startedAt}"
                );
                if (accepted)
                {
                    return message;
                }

                await Task.Delay(2, readCancel).ConfigureAwait(false);
            } while (Environment.TickCount64 - startedAt < timeoutMs);

            _logger.ZLogWarning($"DF11 shared snapshot timeout baseline={counterBefore?.ToString() ?? "none"} timeoutMs={timeoutMs}");
            return null;
        }
        finally
        {
            _dfRequestLock.Release();
        }
    }

    public async Task<float> ReadReplyRatioModeS()
    {
        var receivedCount = await ReadCustomRegister(ReplyRatioS_7_0).ConfigureAwait(false) & 0xFF;
        return MeasurementProfile.ToReplyRatioPercent(receivedCount);
    }

    public async Task<ushort> ReadSelectiveDfCounter()
    {
        return await ReadCustomRegister(DF_RX_CNT, DisposeCancel).ConfigureAwait(false);
    }

    public Task<ModeSDF11?> ReadModeSDf11(byte ic, byte cl)
    {
        
        return RequestDfMessage(new ModeSUF11 { IC = ic, CL = cl}, () => new ModeSDF11(), isValid: msg => msg.IC == ic && msg.CL == cl);
    }

    public Task<ModeSDF4?> ReadModeSDf4(uint icao)
    {
        return RequestDfMessage(new ModeSUF4 { IcaoAddress = icao, RR = 0, DI = 0 }, () => new ModeSDF4(), icao);
    }

    public Task<ModeSDF20?> ReadModeSDf20(uint icao, byte bds)
    {
        ValidateBdsRegister(bds);
        var rr = (byte)(16 + (bds >> 4));
        var rrs = (byte)(bds & 0xF);
        return RequestDfMessage(
            new ModeSUF4 { IcaoAddress = icao, RR = rr, DI = 7, RRS = rrs },
            () => new ModeSDF20 { Bds = GetBdsRegister(bds) },
            icao,
            msg => HasBdsDataSelector(msg, bds));
    }

    public Task<ModeSDF20?> ReadModeSDf20(uint icao, byte ads, byte bds)
    {
        ValidateBdsRegister(bds);
        var adsMsg = GetAdsRegister(ads);
        var rr = (byte)(16 + (bds >> 4));
        var rrs = (byte)(bds & 0xF);
        return RequestDfMessage(
            new ModeSUF20 { IcaoAddress = icao, RR = rr, DI = 7, RRS = rrs, Ads = adsMsg },
            () => new ModeSDF20 { Bds = GetBdsRegister(bds) },
            icao,
            msg => HasBdsDataSelector(msg, bds));
    }

    public Task<ModeSDF4?> ReadModeSDf4(uint icao, byte ads)
    {
        var adsMsg = GetAdsRegister(ads);
        return RequestDfMessage(
            new ModeSUF20 { IcaoAddress = icao, RR = 0, DI = 0, Ads = adsMsg },
            () => new ModeSDF4(),
            icao);
    }

    public Task<ModeSDF5?> ReadModeSDf5(uint icao)
    {
        return RequestDfMessage(new ModeSUF5 { IcaoAddress = icao, RR = 0, DI = 0 }, () => new ModeSDF5(), icao);
    }

    public Task<ModeSDF21?> ReadModeSDf21(uint icao, byte bds)
    {
        ValidateBdsRegister(bds);
        var rr = (byte)(16 + (bds >> 4));
        var rrs = (byte)(bds & 0xF);
        return RequestDfMessage(
            new ModeSUF5 { IcaoAddress = icao, RR = rr, DI = 7, RRS = rrs },
            () => new ModeSDF21 { Bds = GetBdsRegister(bds) },
            icao,
            msg => HasBdsDataSelector(msg, bds));
    }

    public Task<ModeSDF21?> ReadModeSDf21(uint icao, byte ads, byte bds)
    {
        ValidateBdsRegister(bds);
        var adsMsg = GetAdsRegister(ads);
        var rr = (byte)(16 + (bds >> 4));
        var rrs = (byte)(bds & 0xF);
        return RequestDfMessage(
            new ModeSUF21 { IcaoAddress = icao, RR = rr, DI = 7, RRS = rrs, Ads = adsMsg },
            () => new ModeSDF21 { Bds = GetBdsRegister(bds) },
            icao,
            msg => HasBdsDataSelector(msg, bds));
    }

    public Task<ModeSDF5?> ReadModeSDf5(uint icao, byte ads)
    {
        var adsMsg = GetAdsRegister(ads);
        return RequestDfMessage(
            new ModeSUF21 { IcaoAddress = icao, RR = 0, DI = 0, Ads = adsMsg },
            () => new ModeSDF5(),
            icao);
    }

    public Task<ModeSDF0?> ReadModeSDf0(uint icao)
    {
        return ReadModeSAirAirReply(icao, 0, 1, 0);
    }

    public Task<ModeSDF0?> ReadModeSAirAirReply(
        uint icao,
        byte replyLength,
        byte acquisition,
        byte dataSelector
    )
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(replyLength, (byte)1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(acquisition, (byte)1);

        var request = new ModeSUF0
        {
            IcaoAddress = icao,
            ReplyLength = replyLength,
            Acquisition = acquisition,
            DataSelector = dataSelector,
        };
        if (replyLength == 0)
        {
            return RequestDfMessage(request, () => new ModeSDF0(), icao);
        }

        return RequestDfMessage<ModeSDF0>(
            request,
            () => new ModeSDF16 { Bds = GetBdsRegister(dataSelector) },
            icao,
            msg => msg is ModeSDF16 df16 && HasBdsDataSelector(df16, dataSelector)
        );
    }

    public Task<ModeSDF16?> ReadModeSDf16(uint icao, byte bds)
    {
        ValidateBdsRegister(bds);
        return ReadModeSDf16FromUf0(icao, bds);
    }

    private async Task<ModeSDF16?> ReadModeSDf16FromUf0(uint icao, byte bds)
    {
        return await ReadModeSAirAirReply(icao, 1, 0, bds).ConfigureAwait(false)
            as ModeSDF16;
    }
    
    public Task<ModeSDF16?> ReadModeSDf16(uint icao, byte ads, byte bds)
    {
        ValidateBdsRegister(bds);
        var adsMsg = GetAdsRegister(ads);
        return RequestDfMessage(
            new ModeSUF16 { IcaoAddress = icao, ReplyLength = 1, Acquisition = 0, DataSelector = bds, Ads = adsMsg },
            () => new ModeSDF16 { Bds = GetBdsRegister(bds) },
            icao,
            msg => HasBdsDataSelector(msg, bds));
    }
    
    public Task<ModeSDF0?> ReadModeSDf0(uint icao, byte ads)
    {
        var adsMsg = GetAdsRegister(ads);
        return RequestDfMessage(
            new ModeSUF16 { IcaoAddress = icao, ReplyLength = 0, Acquisition = 1, Ads = adsMsg },
            () => new ModeSDF0(),
            icao);
    }

    private static bool HasBdsDataSelector(ModeSDFormatBase msg, byte bds)
    {
        return msg.Bds is BdsAny || msg.Bds?.DataSelector == bds;
    }

    private static void ValidateBdsRegister(byte bds)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bds, 0x10, nameof(bds));
    }
    
    private static AdsBase GetAdsRegister(byte ads)
    {
        switch (ads)
        {
            case 0x05: return new Ads05();
        }
        var ads1 = (byte)(ads >> 4);
        var ads2 = (byte)(ads & 0xF);
        return new AdsAny(ads1, ads2);
    }
    private static BdsBase GetBdsRegister(byte bds)
    {
        switch (bds)
        {
            case 0x10:
                return new Bds10();
            case 0x17:
                return new Bds17();
            case 0x18:
                return new Bds18();
            case 0x19:
                return new Bds19();
            case 0x1A:
                return new Bds1A();
            case 0x1B:
                return new Bds1B();
            case 0x1C:
                return new Bds1C();
            case 0x20:
                return new Bds20();
            case 0x30:
                return new Bds30();
            case 0x40:
                return new Bds40();
            case 0x50:
                return new Bds50();
            case 0x60:
                return new Bds60();
        }
        var bds1 = (byte)(bds >> 4);
        var bds2 = (byte)(bds & 0xF);
        return new BdsAny(bds1, bds2);
    }
}

public class ExSquitterStatistics
{
    public ByteCounters Counters { get; } = new();
    public Periods Periods { get; } = new();
}
public class ByteCounters
{
    public byte Bds05Even { get; set; }
    public byte Bds05Odd { get; set; }
    public byte Bds06Even { get; set; }
    public byte Bds06Odd { get; set; }
    public byte Bds08 { get; set; }
    public byte Bds09GroundSpeed { get; set; }
    public byte Bds09Airspeed { get; set; }
    public byte Bds0A { get; set; }
    public byte Bds61EmergencyPriorityStatus { get; set; }
    public byte Bds61TcasRaBroadcast { get; set; }
    public byte Bds62Old { get; set; }
    public byte Bds62New { get; set; }
    public byte Bds65Airborne { get; set; }
    public byte Bds65Surface { get; set; }
}

public class Periods
{
    public float Bds05Even { get; set; } = float.NaN;
    public float Bds05Odd { get; set; } = float.NaN;
    public float Bds06Even { get; set; } = float.NaN;
    public float Bds06Odd { get; set; } = float.NaN;
    public float Bds08 { get; set; } = float.NaN;
    public float Bds09GroundSpeed { get; set; } = float.NaN;
    public float Bds09Airspeed { get; set; } = float.NaN;
    public float Bds0A { get; set; } = float.NaN;
    public float Bds61EmergencyPriorityStatus { get; set; } = float.NaN;
    public float Bds61TcasRaBroadcast { get; set; } = float.NaN;
    public float Bds62Old { get; set; } = float.NaN;
    public float Bds62New { get; set; } = float.NaN;
    public float Bds65Airborne { get; set; } = float.NaN;
    public float Bds65Surface { get; set; } = float.NaN;
}

