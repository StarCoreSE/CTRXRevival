using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sandbox.ModAPI.Ingame;
using Sandbox.ModAPI.Interfaces;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI.Ingame;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRageMath;

namespace IngameScript
{
    public class Program : MyGridProgram
    {
        public enum Mode
        {
            Lead,
            Shoot,
            Hold,
            Evade,
            Travel
        }

        private bool AllowRedirect = true;
        private string Channel;
        private DroneCommsObject Comms;

        private List<PID> Controllers1D;
        private List<PI3D> Controllers3D;
        private int Count;
        private float Countdown;
        private long Counter;

        // Display Manager
        private readonly DisplayManager display;
        private double EngageRange;
        private int EvadeTime;
        private int FollowThroughTime;
        private MyGyroDriver GyroDriver;
        private bool HasMissiles;
        private bool HasWaypoint; // Track if waypoint is set
        private readonly MyIni Ini = new MyIni();
        private double JerkComp;

        //double jrkLpf = 0;
        private Vector3D jerkLpfVector = Vector3D.Zero;
        private Vector3D LastAcc = Vector3D.Zero;
        private Vector3D LastJrk = Vector3D.Zero;
        private Vector3D LastPos = Vector3D.Zero;

        private readonly ulong LastTime = 0;
        private Vector3D LastVel = Vector3D.Zero;
        private Vector3D LeadPoint = Vector3D.Zero;
        private int LeadTime;
        private double LoiterRange;
        private readonly Queue<double> Lpf = new Queue<double>();
        private readonly List<IMyTerminalBlock> MainWeapons = new List<IMyTerminalBlock>();
        private Dictionary<string, int> MainWepMap;
        private double maxInstructions;
        private double MinFriendlyRange = 1000;
        private double MissileTolerance;
        private readonly List<IMyTerminalBlock> MissWeapons = new List<IMyTerminalBlock>();
        private readonly ShPbApi MyShApi;
        private readonly WcPbApi MyWcApi;

        private List<double> runtimes = new List<double>(new double[100]);
        private double maxRuntime = 0;
        private DateTime frameStartTime;

        private List<double> runtimeSamples = new List<double>(new double[60]); // 60 samples like Isy's
        private int runtimeIndex = 0;


        private readonly StateRing Navigation = new StateRing();
        // This file contains your actual script.
        //
        // You can either keep all your code here, or you can create separate
        // code files to make your program easier to navigate while coding.
        //
        // Go to:
        // https://github.com/malware-dev/MDK-SE/wiki/Quick-Introduction-to-Space-Engineers-Ingame-Scripts
        //
        // to learn more about ingame scripts.

        /*
         * R e a d m e
         * -----------
         *
         * In this file you can include any instructions or other comments you want to have injected onto the
         * top of your final script. You can safely delete this file if you do not want any such comments.
         */

        // Performance monitoring variables
        private readonly StringBuilder perfData = new StringBuilder("No performance Information available!");
        private int perfIndex;
        private readonly List<int> perfInstructions = new List<int>(new int[100]);
        private readonly List<string> perfKnownKeys = new List<string>(); // All known method names
        private readonly Dictionary<string, int> perfMethods = new Dictionary<string, int>(); // Updated every frame
        private readonly List<double> perfRuntimes = new List<double>(new double[100]);
        private DateTime perfStartTime;

        private string[] perfSteps =
        {
            "Travel", "Lead", "Shoot", "FollowThrough", "TargetSelection", "WeaponManagement",
            "Communications", "Navigation", "ThrustControl", "GyroControl"
        };

        private long PriorityTarget;
        private IMyBroadcastListener RedirectListener;
        private string RedirectTag = "TargetRedirect";
        private IMyRemoteControl RemoteControl;
        private bool RunPerm, Run, ShootOn, ShootNScoot;
        private MySelector Selector;
        private double shootAngle = -1;
        private double shootDisplacement = -1;
        private int ShootTime;
        private double Speed = 80;
        private bool Startup = true;
        private ThirdsTimer StateTimer;
        private MyDetectedEntityInfo Target, Target2, Obstacle;
        private Vector3D TargetAcc = Vector3D.Zero;
        private Vector3D TargetJrk = Vector3D.Zero;

        private Vector3D TargetPos = Vector3D.Zero;
        private Vector3D TargetVel = Vector3D.Zero;

        private Dictionary<MyDetectedEntityInfo, float> temp;
        private List<IMyTerminalBlock> TempTermBlocks = new List<IMyTerminalBlock>();
        private List<MyDetectedEntityInfo> Threats, Obstacles;
        private MyThrustDriver ThrustDriver;
        private double Tolerance = .01;
        private ulong TotalTime;
        private int TravelTime;
        private Vector3D Waypoint = Vector3D.Zero; // Changed from Center to Waypoint
        private double WaypointRange = 100; // Distance to consider waypoint "reached"

        Vector3D lastThrustTarget = Vector3D.Zero;
        Vector3D currentThrustTarget = Vector3D.Zero;
        Vector3D lastGyroTangent = Vector3D.Zero;
        Vector3D currentGyroTangent = Vector3D.Zero;
        Vector3D lastGyroNormal = Vector3D.Zero;
        Vector3D currentGyroNormal = Vector3D.Zero;
        int movementUpdateTick = 0;

        public Program()
        {
            Runtime.UpdateFrequency = UpdateFrequency.Update1;
            MyWcApi = new WcPbApi();
            MyWcApi.Activate(Me);
            MyShApi = new ShPbApi(Me);
            display = new DisplayManager();
            if (Me.CustomData == "")
                BasicConfig();
            Config();
        }

        public void Config()
        {
            MyIniParseResult result;
            if (!Ini.TryParse(Me.CustomData, out result))
                throw new Exception(result.ToString());
            Controllers1D = new List<PID>
            {
                new PID(Ini, "Yaw", this),
                new PID(Ini, "Pitch", this),
                new PID(Ini, "Roll", this),
                new PID(Ini, "E1Range", this),
                new PID(Ini, "F1Range", this),
                new PID(Ini, "Oversteer", this),
                new PID(Ini, "WaypointRange", this), // Renamed from MaxCd
                new PID(Ini, "E2Range", this)
            };
            Controllers3D = new List<PI3D>
            {
                new PI3D(Ini, "Thrust", this)
            };
            EngageRange = Ini.Get("Settings", "EngageRange").ToDouble();
            LoiterRange = Ini.Get("Settings", "LoiterRange").ToDouble();
            TravelTime = Ini.Get("Timing", "Travel").ToInt32();
            LeadTime = Ini.Get("Timing", "Lead").ToInt32();
            ShootTime = Ini.Get("Timing", "Shoot").ToInt32();
            FollowThroughTime = Ini.Get("Timing", "FollowThrough").ToInt32();
            EvadeTime = Ini.Get("Timing", "Evade").ToInt32();
            MinFriendlyRange = Ini.Get("Settings", "MinFriendlyRange").ToDouble();
            Counter = Ini.Get("Settings", "Counter").ToInt64();
            Channel = Ini.Get("Settings", "Channel").ToString();

            // Parse GPS waypoint if provided
            var gpsString = Ini.Get("Settings", "Waypoint").ToString();
            if (!string.IsNullOrEmpty(gpsString))
                ParseGPS(gpsString);
            else
                HasWaypoint = false;

            WaypointRange = Ini.Get("Settings", "WaypointRange").ToDouble();
            Speed = Ini.Get("Settings", "Speed").ToDouble();
            JerkComp = Ini.Get("Settings", "JerkComp").ToDouble();
            MissileTolerance = Ini.Get("Settings", "MissileTolerance").ToDouble();
            var kExposure = Ini.Get("Priority", "kExposure").ToDouble();
            var kSize = Ini.Get("Priority", "kSize").ToDouble();
            var kThreat = Ini.Get("Priority", "kThreat").ToDouble();
            Selector = new MySelector(kExposure, kSize, kThreat, Waypoint, this);
            Tolerance = Ini.Get("Settings", "Tolerance").ToDouble();
            ShootNScoot = Ini.Get("Settings", "ShootNScoot").ToBoolean();
            Ini.Clear();
            TempTermBlocks.Clear();
            TempTermBlocks = new List<IMyTerminalBlock>();
            GridTerminalSystem.GetBlocksOfType<IMyRemoteControl>(TempTermBlocks);
            RemoteControl = TempTermBlocks.First() as IMyRemoteControl;
            GyroDriver = new MyGyroDriver(Controllers1D[0], Controllers1D[1], Controllers1D[2], GridTerminalSystem,
                RemoteControl, this);
            ThrustDriver = new MyThrustDriver(Controllers3D[0], GridTerminalSystem, RemoteControl, this);
            Comms = new DroneCommsObject(Channel, IGC);
            RedirectTag = Ini.Get("Settings", "RedirectTag").ToString();
            if (string.IsNullOrEmpty(RedirectTag)) RedirectTag = "TargetRedirect";
            AllowRedirect = Ini.Get("Settings", "AllowRedirect").ToBoolean();
            RedirectListener = IGC.RegisterBroadcastListener(RedirectTag);
            SetStateRing();
            GetWeapons();
        }

        // GPS parsing method
        public void ParseGPS(string gpsString)
        {
            try
            {
                // GPS format: GPS:Name:X:Y:Z:#Color:
                var parts = gpsString.Split(':');
                if (parts.Length >= 5)
                {
                    var x = double.Parse(parts[2]);
                    var y = double.Parse(parts[3]);
                    var z = double.Parse(parts[4]);
                    Waypoint = new Vector3D(x, y, z);
                    HasWaypoint = true;
                    display.AddDebugInfo($"Waypoint set to: {Waypoint}");
                }
                else
                {
                    HasWaypoint = false;
                    display.AddDebugInfo("Invalid GPS format");
                }
            }
            catch
            {
                HasWaypoint = false;
                display.AddDebugInfo("Failed to parse GPS coordinates");
            }
        }

        public void SetStateRing()
        {
            Action TravelOSR = delegate { StateTimer = new ThirdsTimer(TravelTime * 60); };
            Action TravelOSF = delegate { StateTimer.Reset(); };
            Action LeadOSR = delegate { StateTimer = new ThirdsTimer(LeadTime * 60); };
            Action LeadOSF = delegate { StateTimer.Reset(); };
            Action ShootOSR = delegate
            {
                StateTimer = new ThirdsTimer(ShootTime * 60);
                ShootOn = true;
            };
            Action ShootOSF = delegate
            {
                StateTimer.Reset();
                ShootOn = false;
            };
            Action FollowThroughOSR = delegate { StateTimer = new ThirdsTimer(FollowThroughTime * 60); };
            Action FollowThroughOSF = delegate { StateTimer.Reset(); };

            Navigation.Add("Travel", TravelOSR, Travel, TravelOSF);
            Navigation.Add("Lead", LeadOSR, Lead, LeadOSF);
            Navigation.Add("Shoot", ShootOSR, Shoot, ShootOSF);
            Navigation.Add("FollowThrough", FollowThroughOSR, FollowThrough, FollowThroughOSF);
            // Removed Evade - now cycles: Travel -> Lead -> Shoot -> FollowThrough -> Travel
            Navigation.Start();
        }

        // Performance monitoring methods
        private void StartPerformanceTimer(bool reset = false)
        {
            if (reset) perfStartTime = DateTime.Now;
        }

        private void UpdatePerformanceData(string methodName)
        {
            var instructions = Runtime.CurrentInstructionCount;
            var runtime = (DateTime.Now - perfStartTime).TotalMilliseconds;

            if (!perfMethods.ContainsKey(methodName))
            {
                perfMethods[methodName] = 0;
                perfKnownKeys.Add(methodName);
            }

            perfMethods[methodName] = instructions;

            // Update frame-level stats when completing a full cycle (Count == 0, which means we just reset from 4)
            // This happens after case 4 increments Count to 5, then Count resets to 0
            if (Count == 0)
            {
                perfIndex = perfIndex >= 99 ? 0 : perfIndex + 1;

                if (instructions > maxInstructions)
                    maxInstructions = instructions;
                perfInstructions[perfIndex] = instructions;

                if (runtime > maxRuntime)
                    maxRuntime = runtime;
                perfRuntimes[perfIndex] = runtime;

                // Update the performance display data
                perfData.Clear();
                perfData.Append(FormatPerfData());
            }
        }

        private string FormatPerfData()
        {
            var sb = new StringBuilder();

            sb.AppendLine($"Instructions: {Runtime.CurrentInstructionCount} / {Runtime.MaxInstructionCount}");
            sb.AppendLine($"Max Instructions: {maxInstructions} / {Runtime.MaxInstructionCount}");

            if (perfInstructions.Count > 0)
            {
                var avgInstr = perfInstructions.Where(x => x > 0).DefaultIfEmpty(0).Average();
                sb.AppendLine($"Avg Instructions: {Math.Floor(avgInstr)} / {Runtime.MaxInstructionCount}");
            }

            sb.AppendLine();
            sb.AppendLine($"Last Runtime: {Runtime.LastRunTimeMs:N2} ms");
            sb.AppendLine($"Max Runtime: {maxRuntime:N4} ms");

            if (perfRuntimes.Count > 0)
            {
                var avgRuntime = perfRuntimes.Where(x => x > 0).DefaultIfEmpty(0).Average();
                sb.AppendLine($"Avg Runtime: {avgRuntime:N3} ms");
            }

            sb.AppendLine();
            sb.AppendLine("Instructions per Method:");

            foreach (var name in perfKnownKeys)
            {
                var val = perfMethods.ContainsKey(name) ? perfMethods[name] : 0;
                sb.AppendLine($"- {name}: {val}");
            }

            // Add some useful diagnostics
            sb.AppendLine();
            sb.AppendLine($"Count Cycle: {Count}");
            sb.AppendLine($"State: {Navigation.Name()}");
            sb.AppendLine($"Total Time: {TotalTime}");

            return sb.ToString();
        }

        public void Main(string argument, UpdateType updateSource)
        {
            // Handle GPS argument input
            if (!string.IsNullOrEmpty(argument) && argument.StartsWith("GPS:"))
            {
                ParseGPS(argument);
                display.UpdateDisplay();
                Echo(display.GetDisplayContent());
                return;
            }

            if (Run)
            {
                TotalTime++;
                StateTimer.Tick(true);

                // The efficient execution pattern from the old script
                if (Count % 3 == 0)
                {
                    Navigation.Run();
                }
                else if (Count % 3 == 1)
                {
                    ThrustDriver.Run();
                    GyroDriver.Run();
                }
                else if (Count == 2)
                {
                    Target = PickTarget();
                }
                else if (Count == 5)
                {
                    AssignTarget();
                    ShootMissiles();
                }
                else if (Count == 8)
                {
                    CheckMessages();
                }

                // Only update display data every 9th tick (when Count resets to 0)
                if (Count == 0)
                {
                    UpdateDisplayData();
                    display.UpdateDisplay();
                    Echo(display.GetDisplayContent());
                }

                Count++;
                if (Count >= 9)
                {
                    Count = 0;
                }
            }
            else
            {
                // Standby mode - update every tick since it's lightweight
                display.Clear();
                display.AddStatusInfo("Drone standing by.");
                display.AddStatusInfo("Run Permission: " + RunPerm.ToString());
                display.AddStatusInfo("Launch in: " + Countdown.ToString("0.0") + " seconds");

                string message = Comms.RecieveMessages();
                Comms.ClearMessages();
                display.AddStatusInfo("Message: " + message);

                display.UpdateDisplay();
                Echo(display.GetDisplayContent());

                if (message == "Begin" && !Run && !RunPerm)
                {
                    Config();
                    Countdown = new Random((int)Me.EntityId).Next(1, 20);
                    RunPerm = true;
                }
                else if (!string.IsNullOrEmpty(argument) && !Run && !RunPerm)
                {
                    Comms.SendMessage(argument);
                    Config();
                    Countdown = new Random((int)Me.EntityId).Next(1, 5);
                    RunPerm = true;
                }

                if (RunPerm && Countdown > 0 && !Run)
                    Countdown -= 1.0f / 60.0f;
                else if (RunPerm && Countdown <= 0 && !Run)
                    Run = true;
            }
        }

// Keep your UpdateDisplayData method but make it lighter:
        private void UpdateDisplayData()
        {
            // Core status information
            var currentWcFocus = MyWcApi._getAiFocus(Me.CubeGrid.EntityId, 0);
            var targetName = currentWcFocus.EntityId != 0 ? currentWcFocus.Name : Target.Name ?? "None";
            display.SetTargetInfo(targetName);
            display.SetCurrentMode(Navigation.Name() + " " + StateTimer.Acc);
            display.SetShieldInfo(MyShApi.GetShieldPercent().ToString("P0"));

            // Waypoint information
            if (HasWaypoint)
            {
                var distToWaypoint = (Waypoint - Me.CubeGrid.GetPosition()).Length();
                display.SetWaypointDistance(distToWaypoint);
            }

            // Shooting data
            if (Navigation.Name() == "Shoot" || Navigation.Name() == "Lead")
            {
                display.SetShootingData(shootAngle, shootDisplacement);
            }

            // Proper performance tracking like Isy's script
            UpdatePerformanceTracking();

            var perfData = FormatPerformanceData();
            display.SetPerformanceData(perfData);
        }

        private void UpdatePerformanceTracking()
        {
            // Track runtime over time like Isy's script
            double currentRuntime = Runtime.LastRunTimeMs;

            runtimeIndex = runtimeIndex >= 99 ? 0 : runtimeIndex + 1;
            runtimes[runtimeIndex] = currentRuntime;

            if (currentRuntime > maxRuntime)
                maxRuntime = currentRuntime;
        }

        private string FormatPerformanceData()
        {
            var sb = new StringBuilder();

            // Current tick info
            sb.AppendLine($"Instructions: {Runtime.CurrentInstructionCount} / {Runtime.MaxInstructionCount}");
            sb.AppendLine($"Max Instructions: {maxInstructions} / {Runtime.MaxInstructionCount}");

            if (perfInstructions.Count > 0)
            {
                var avgInstr = perfInstructions.Where(x => x > 0).DefaultIfEmpty(0).Average();
                sb.AppendLine($"Avg Instructions: {Math.Floor(avgInstr)} / {Runtime.MaxInstructionCount}");
            }

            sb.AppendLine();

            // Runtime tracking with proper averaging
            double currentRuntime = Runtime.LastRunTimeMs;

            // Update runtime samples
            runtimeIndex = runtimeIndex >= 59 ? 0 : runtimeIndex + 1;
            runtimeSamples[runtimeIndex] = currentRuntime;

            // Track max
            if (currentRuntime > maxRuntime)
                maxRuntime = currentRuntime;

            // Calculate average
            double avgRuntime = runtimeSamples.Where(x => x > 0).DefaultIfEmpty(0).Average();

            sb.AppendLine($"Last Runtime: {currentRuntime:N3} ms");
            sb.AppendLine($"Max Runtime: {maxRuntime:N3} ms");
            sb.AppendLine($"Avg Runtime: {avgRuntime:N3} ms");

            sb.AppendLine();
            sb.AppendLine("Instructions per Method:");

            foreach (var name in perfKnownKeys)
            {
                var val = perfMethods.ContainsKey(name) ? perfMethods[name] : 0;
                sb.AppendLine($"- {name}: {val}");
            }

            // Add some useful diagnostics
            sb.AppendLine();
            sb.AppendLine($"Count Cycle: {Count}");
            sb.AppendLine($"State: {Navigation.Name()}");
            sb.AppendLine($"Total Time: {TotalTime}");

            return sb.ToString();
        }

        private void UpdateStandbyDisplay()
        {
            display.AddStatusInfo("Drone standing by.");
            display.AddStatusInfo("Run Permission: " + RunPerm);
            display.AddStatusInfo("Launch in: " + Countdown.ToString("0.0") + " seconds");
        }

        public void Travel()
        {
            LocateObjectives();

            var vForward = ThrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var vNmeRange = Target.Position - Me.CubeGrid.GetPosition();
            var vFndrange = Obstacle.Position - Me.CubeGrid.GetPosition();

            // Use CONSISTENT range target - don't switch between Loiter and Engage
            var targetRange = EngageRange; // Or LoiterRange - pick ONE and stick with it

            // Simplified range control - primary goal
            Controllers1D[3].Load(targetRange, vNmeRange.Length());
            var rangeError = Controllers1D[3].Run();

            // Friendly avoidance - secondary goal
            Controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + MinFriendlyRange));
            var avoidanceForce = Controllers1D[4].Run();

            // Keep the original movement structure but with better balance
            var moveDirection = Vector3D.Zero;

            // Calculate all the forces like the original, but with better tuning
            var eForward = Math.Max(0, (Speed - vForward.Length()) * 0.2); // Gentler forward thrust
            var eNmeRange = rangeError * 1.0; // Reduced range control aggressiveness  
            var eFndrange = avoidanceForce;
            var eEvade = 0.5; // Much reduced orbital movement

            if (double.IsNaN(eNmeRange)) eNmeRange = 0;
            if (double.IsNaN(eFndrange)) eFndrange = 0;

            // Apply forces using original logic (which was working)
            if (!Startup)
            {
                if (!double.IsNaN(vForward.X) && !vForward.IsZero())
                    moveDirection += Vector3D.Normalize(vForward) * eForward;
                else
                    moveDirection += ThrustDriver.ForwardBlock.WorldMatrix.Forward * eForward;

                if (!double.IsNaN(vNmeRange.X) && !vNmeRange.IsZero())
                    moveDirection += Vector3D.Normalize(vNmeRange) * -eNmeRange; // Keep original sign

                if (!double.IsNaN(vFndrange.X) && !vFndrange.IsZero())
                    moveDirection += Vector3D.Normalize(vFndrange) * -eFndrange;

                if (!double.IsNaN(vNmeRange.X) && !vForward.IsZero())
                {
                    var vEvade = Vector3D.Normalize(Vector3D.Cross(vForward, vNmeRange));
                    moveDirection += vEvade * eEvade;
                }

                moveDirection = Vector3D.Normalize(moveDirection);
            }
            else
            {
                moveDirection = ThrustDriver.ForwardBlock.WorldMatrix.Forward;
            }

            // Normalize and apply speed limit
            if (!moveDirection.IsZero()) moveDirection = Vector3D.Normalize(moveDirection);

            // Reduced speed for better control
            var motionVector = moveDirection * (Speed * 0.7); // Reduced from full speed
            ThrustDriver.Load(motionVector);

            // Simplified orientation control
            Controllers1D[5].Load(0, ThrustDriver.Error.Length());
            var oversteer = Controllers1D[5].Run();

            var tangent = Vector3D.Zero;
            if (ThrustDriver.ForwardBlock.GetShipSpeed() > Speed / 3) // Reduced startup threshold
                Startup = false;

            if (!Startup)
            {
                tangent = Vector3D.Normalize(vForward + Vector3D.Normalize(-ThrustDriver.Error) * oversteer);
                var normal = Vector3D.Cross(vForward, Target.Position - Me.CubeGrid.GetPosition());
                normal = Vector3D.Normalize(normal);
                GyroDriver.Load(tangent, normal);
            }

            // State transition logic - simplified
            if ((StateTimer.Dn && !Target.IsEmpty()) ||
                (!Target.IsEmpty() && ShootNScoot && MyWcApi.IsWeaponReadyToFire(MainWeapons.First())))
                Navigation.Inc();
        }

        public void Lead()
        {
            LocateObjectives();

            if (MainWeapons.Count == 0 || !MainWeapons.First().IsFunctional || Target.IsEmpty())
            {
                Travel();
                return;
            }

            var currentRange = (Target.Position - Me.CubeGrid.GetPosition()).Length();

            // Targeting calculations with proper null checks
            var timeDelta = (int)(TotalTime - LastTime);
            LastPos = TargetPos;

            // Add safety checks for WC API call
            Vector3D? predictedPos = null;
            try
            {
                // Check if we have a valid weapon and target before calling WC API
                if (MainWeapons.First() != null &&
                    MainWeapons.First().IsFunctional &&
                    Target.EntityId != 0 &&
                    MainWepMap != null &&
                    MainWepMap.Count > 0)
                    predictedPos = MyWcApi.GetPredictedTargetPosition(MainWeapons.First(), Target.EntityId,
                        MainWepMap.First().Value);
            }
            catch (Exception ex)
            {
                // Only echo errors occasionally to avoid spam
                if (Count % 30 == 0)
                    display.AddDebugInfo($"WC API Error: {ex.Message}");
                predictedPos = null;
            }

            // Use predicted position if valid, otherwise fall back to actual target position
            TargetPos = predictedPos ?? Target.Position;

            LastVel = TargetVel;
            TargetVel = TargetPos - LastPos;
            LastAcc = TargetAcc;
            TargetAcc = TargetVel - LastVel;
            LastJrk = TargetJrk;
            TargetJrk = TargetAcc - LastAcc;

            Lpf.Enqueue(TargetJrk.Length());
            if (Lpf.Count() > 15)
                Lpf.Dequeue();
            jerkLpfVector = Vector3D.Zero;
            foreach (var x in Lpf)
                jerkLpfVector += x;
            if (Lpf.Count() > 0)
                jerkLpfVector = jerkLpfVector / Lpf.Count();

            // CONSISTENT movement - use same logic as Travel() but with EngageRange
            var vForward = ThrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var vNmeRange = Target.Position - Me.CubeGrid.GetPosition();
            var vFndrange = Obstacle.Position - Me.CubeGrid.GetPosition();

            // Same range control as Travel() - NO SWITCHING
            Controllers1D[3].Load(EngageRange, vNmeRange.Length());
            var rangeError = Controllers1D[3].Run();

            Controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + MinFriendlyRange));
            var avoidanceForce = Controllers1D[4].Run();

            // Use the same balanced movement as Travel()
            var vEvade = Vector3D.Normalize(Vector3D.Cross(vForward, vNmeRange));

            var moveDirection = Vector3D.Zero;

            double eForward = 3; // Reduced forward during aiming
            var eNmeRange = rangeError * 0.8; // Slightly reduced range control during aiming
            var eFndrange = avoidanceForce;
            var eEvade = 0.3; // Gentle orbital during aiming

            if (double.IsNaN(eNmeRange)) eNmeRange = 0;
            if (double.IsNaN(eFndrange)) eFndrange = 0;

            // Same structure as Travel() for consistency
            if (!double.IsNaN(vForward.X) && !vForward.IsZero())
                moveDirection += Vector3D.Normalize(vForward) * eForward;
            else
                moveDirection += ThrustDriver.ForwardBlock.WorldMatrix.Forward * eForward;

            if (!double.IsNaN(vNmeRange.X) && !vNmeRange.IsZero())
                moveDirection += Vector3D.Normalize(vNmeRange) * -eNmeRange;

            if (!double.IsNaN(vFndrange.X) && !vFndrange.IsZero())
                moveDirection += Vector3D.Normalize(vFndrange) * -eFndrange;

            if (!double.IsNaN(vEvade.X) && !vForward.IsZero())
                moveDirection += vEvade * eEvade;

            if (!moveDirection.IsZero()) moveDirection = Vector3D.Normalize(moveDirection);

            // Reduced speed for better control
            var motionVector = moveDirection * Speed * 0.7; // Reduced from full speed
            ThrustDriver.Load(motionVector);

            // Aiming logic (keep existing)
            LeadPoint = Me.CubeGrid.GetPosition() - TargetPos;
            if (JerkComp != 0)
                LeadPoint += Math.Pow(vNmeRange.Length() * JerkComp, 3) * (1 / 6) * jerkLpfVector;

            var tangent = Vector3D.Normalize(LeadPoint);
            var normal = Vector3D.Zero;
            GyroDriver.Load(tangent, normal);

            // Add safety check for weapon ready state
            var weaponReady = false;
            try
            {
                if (MainWeapons.First() != null && MainWeapons.First().IsFunctional)
                    weaponReady = MyWcApi.IsWeaponReadyToFire(MainWeapons.First());
            }
            catch
            {
                weaponReady = false;
            }

            if (StateTimer.Dn || !weaponReady)
                Navigation.Inc();
        }

        public void Shoot()
        {
            Lead();

            var found = LocateObjectives();
            var targetVec = LeadPoint;
            targetVec = Vector3D.Normalize(targetVec);
            var aimVector = ThrustDriver.ForwardBlock.WorldMatrix.Forward;
            var angle = Math.Abs(Math.Acos(Vector3D.Dot(targetVec, aimVector)) - MathHelper.Pi);
            var displ = angle * (Target.Position - Me.WorldMatrix.Translation).Length();
            shootAngle = MathHelper.ToDegrees(angle);
            shootDisplacement = displ;

            try
            {
                // More forgiving shooting conditions to compensate for choppy movement
                var shouldShoot = false;

                // Primary condition: Good alignment and low jerk
                if (ShootOn && displ < Tolerance && jerkLpfVector.Length() < 4)
                    shouldShoot = true;
                // Secondary condition: Acceptable alignment with very low jerk (for when movement is steady)
                else if (ShootOn && displ < Tolerance * 2 && jerkLpfVector.Length() < 1.5)
                    shouldShoot = true;
                // Tertiary condition: WeaponCore thinks we're aligned (trust WC's calculations)
                else if (ShootOn && MainWeapons.Count > 0 && MainWepMap != null && MainWepMap.Count > 0)
                    try
                    {
                        if (MyWcApi.IsTargetAligned(MainWeapons.First(), Target.EntityId, MainWepMap.First().Value))
                            shouldShoot = true;
                    }
                    catch
                    {
                        // Ignore WC API errors, fall back to our calculations
                    }

                if (shouldShoot)
                    foreach (var weapon in MainWeapons)
                        if (weapon.IsFunctional)
                            MyWcApi.FireWeaponOnce(weapon);
            }
            catch (Exception e)
            {
                display.AddDebugInfo("Shoot error: " + e.Message);
            }

            if (StateTimer.Dn || !MyWcApi.IsWeaponReadyToFire(MainWeapons.First()))
                Navigation.Inc();
        }

        public void FollowThrough()
        {
            Lead();

            if (StateTimer.Dn)
                Navigation.Inc();
        }

        public MyDetectedEntityInfo PickTarget()
        {
            var lastId = Target.EntityId;
            var defaultEnt = new MyDetectedEntityInfo();

            // FIRST: Check if WeaponCore has an AI focus - this is GOD
            var wcFocus = MyWcApi._getAiFocus(Me.CubeGrid.EntityId, 0);
            if (wcFocus.EntityId != 0)
            {
                // Only add debug info if target changed
                if (wcFocus.EntityId != lastId)
                {
                    display.AddDebugInfo($"Using WC AI Focus: {wcFocus.Name} (ID: {wcFocus.EntityId})");
                }

                // Reset PID controllers if target changed
                if (wcFocus.EntityId != lastId)
                    foreach (var controller in Controllers1D)
                        controller.Reset();

                return wcFocus; // WC AI focus is absolute priority
            }

            // SECOND: Check for priority target from communications
            if (PriorityTarget != 0)
            {
                if (Threats.Count == 0)
                {
                    if (Obstacles.Count == 0)
                        return defaultEnt;
                    return Obstacles.First();
                }

                temp?.Clear();
                temp = new Dictionary<MyDetectedEntityInfo, float>();
                MyWcApi.GetSortedThreats(MainWeapons.First(), temp);

                // Look for the priority target in the threats list
                foreach (var target in temp)
                    if (target.Key.EntityId == PriorityTarget)
                    {
                        // Only add debug info if target changed
                        if (target.Key.EntityId != lastId)
                        {
                            display.AddDebugInfo(
                                $"Using Priority Target: {target.Key.Name} (ID: {target.Key.EntityId})");
                        }

                        if (target.Key.EntityId != lastId)
                            foreach (var controller in Controllers1D)
                                controller.Reset();

                        return target.Key;
                    }
            }

            // THIRD: Fall back to automatic selection only if no WC focus and no priority
            if (Threats.Count == 0)
                if (Obstacles.Count == 0)
                    return defaultEnt;
                else
                    return Obstacles.First();

            temp?.Clear();
            temp = new Dictionary<MyDetectedEntityInfo, float>();
            MyWcApi.GetSortedThreats(MainWeapons.First(), temp);
            Selector.GetCoT(temp);
            Selector.GetValues(temp);

            double closestObstacle = 1000000;
            foreach (var obstacle in Threats)
            {
                var dist = obstacle.Position - Me.CubeGrid.GetPosition();
                if (dist.Length() < closestObstacle)
                {
                    closestObstacle = dist.Length();
                    Obstacle = obstacle;
                }
            }

            var newTarget = Selector.SelectTarget();

            if (newTarget.EntityId != lastId)
            {
                foreach (var controller in Controllers1D)
                    controller.Reset();

                // Only add debug info when target actually changes
                display.AddDebugInfo($"Auto-selected target: {newTarget.Name} (ID: {newTarget.EntityId})");
            }

            return newTarget;
        }

        public bool LocateObjectives()
        {
            var found = false;
            temp?.Clear();
            temp = new Dictionary<MyDetectedEntityInfo, float>();
            //check if the main gun still exists
            /*   foreach (var weapon in MainWeapons)
                   if (!weapon.IsFunctional)
                       MainWeapons.Remove(weapon); */

            // Safety check for weapons
            if (MainWeapons.Count == 0)
            {
                GetWeapons(); // Try to reload weapons
                if (MainWeapons.Count == 0)
                    return false; // No weapons available
            }

            // Remove broken weapons
            for (var i = MainWeapons.Count - 1; i >= 0; i--)
                if (!MainWeapons[i].IsFunctional)
                    MainWeapons.RemoveAt(i);

            if (MainWeapons.Count == 0)
                return false;
            MyWcApi.GetSortedThreats(MainWeapons.First(), temp);
            Threats?.Clear();
            Obstacles?.Clear();
            Threats = new List<MyDetectedEntityInfo>();
            Obstacles = new List<MyDetectedEntityInfo>();
            foreach (var ent in temp)
            {
                if (ent.Key.Relationship == MyRelationsBetweenPlayerAndBlock.Enemies &&
                    ent.Key.Type == MyDetectedEntityType.LargeGrid)
                    Threats.Add(ent.Key);
                else if (ent.Key.Relationship != MyRelationsBetweenPlayerAndBlock.Enemies &&
                         ent.Key.Type == MyDetectedEntityType.LargeGrid)
                    Obstacles.Add(ent.Key);
                if (ent.Key.EntityId == Target.EntityId)
                    Target = ent.Key;
                else if (ent.Key.EntityId == Obstacle.EntityId)
                    Obstacle = ent.Key;
            }

            return found;
        }

        public void AssignTarget()
        {
            if (Target.EntityId != 0)
            {
                // Only set WC targets for weapons, don't override the AI focus
                // The AI focus should already be set by the player/WC system
                foreach (var weapon in MainWeapons)
                    MyWcApi.SetWeaponTarget(weapon, Target.EntityId);
                foreach (var weapon in MissWeapons)
                    MyWcApi.SetWeaponTarget(weapon, Target.EntityId);
            }
        }

        public void CheckMessages()
        {
            // Handle regular drone communications
            Comms.RecieveMessages();
            foreach (var message in Comms.Messages)
            {
                var messageType = message.Split(':')[0];
                if (messageType.ToLower() == "Priority".ToLower())
                {
                    var name = message.Split(':')[1];
                    if (name == "0")
                        PriorityTarget = 0;
                    foreach (var target in Threats)
                        if (target.Name.Contains(name))
                            PriorityTarget = target.EntityId;
                }
                else if (messageType.ToLower() == "Loiter".ToLower())
                {
                    var name = message.Split(':')[1];
                    double a = 0;
                    double.TryParse(name, out a);
                    if (a != 0)
                        LoiterRange = a;
                }
                else if (messageType.ToLower() == "Range".ToLower())
                {
                    var name = message.Split(':')[1];
                    double a = 0;
                    double.TryParse(name, out a);
                    if (a != 0)
                        EngageRange = a;
                }
                else if (messageType.ToLower() == "AllowRedirect".ToLower())
                {
                    AllowRedirect = !AllowRedirect;
                    display.AddDebugInfo($"Allow Target Redirects: {AllowRedirect}");
                }
            }

            Comms.ClearMessages();

            // Handle target redirect messages
            while (RedirectListener.HasPendingMessage)
            {
                var redirectMsg = RedirectListener.AcceptMessage();
                if (redirectMsg.Tag == RedirectTag && AllowRedirect)
                {
                    var targetId = (long)redirectMsg.Data;
                    MyWcApi.SetAiFocus(Me, targetId);
                    display.AddDebugInfo($"Target redirected to: {targetId}");
                }
            }
        }

        public void ShootMissiles()
        {
            if (!HasMissiles)
                return;
            var meVel = ThrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var mePos = Me.WorldMatrix.Translation;
            var closestApproach = ClosestApproach(mePos, meVel, Target.Position, Target.Velocity);
            if (MissWeapons.Count == 0)
                return;
            if (Target.EntityId != 0)
                if (closestApproach < MissileTolerance)
                    if (MissWeapons.First().IsFunctional)
                        if (MyWcApi.IsWeaponReadyToFire(MissWeapons.First()))
                            foreach (var weapon in MissWeapons)
                                if (weapon.IsFunctional)
                                    MyWcApi.FireWeaponOnce(weapon);
        }

        public static double ClosestApproach(Vector3 pos1, Vector3 vel1, Vector3 pos2, Vector3 vel2)
        {
            //float t = 0;
            var dv = vel1 - vel2;
            var dv2 = Vector3.Dot(dv, dv);

            var w0 = pos1 - pos2;
            var time = -Vector3.Dot(w0, dv) / dv2;
            if (time <= 0)
                return -1;

            var p1 = pos1 + time * vel1;
            var p2 = pos2 + time * vel2;

            return (p1 - p2).Length();
        }

        public void GetWeapons()
        {
            //Get a list of WC Weapons
            var tempWeapons = new List<MyDefinitionId>();
            MainWepMap = new Dictionary<string, int>(); // Initialize here
            MyWcApi.GetAllCoreTurrets(tempWeapons);
            var definitionSubIds = new List<string>();
            tempWeapons.ForEach(d => definitionSubIds.Add(d.SubtypeName));

            //GetMain fixed launchers
            MainWeapons.Clear(); // Clear before adding
            var mainGroup = GridTerminalSystem.GetBlockGroupWithName("Main");
            if (mainGroup != null) mainGroup.GetBlocks(MainWeapons);

            //GetMain Missile launchers
            MissWeapons.Clear(); // Clear before adding
            var missGroup = GridTerminalSystem.GetBlockGroupWithName("Miss");
            if (missGroup != null)
            {
                missGroup.GetBlocks(MissWeapons);
                HasMissiles = true;
            }

            // Only try to get weapon map if we have weapons
            if (MainWeapons.Count > 0 && MainWeapons.First() != null)
                try
                {
                    MyWcApi.GetBlockWeaponMap(MainWeapons.First(), MainWepMap);
                }
                catch
                {
                    display.AddDebugInfo("Failed to get weapon map");
                    MainWepMap = new Dictionary<string, int>(); // Ensure it's not null
                }
        }

        public void BasicConfig()
        {
            Me.CustomData = @"[Yaw]
Kp=3
Ki=.14
Ki2=.003
Kd=1.0
Clamp=2
[Pitch]
Kp=3
Ki=.14
Ki2=.003
Kd=1.0
Clamp=2
[Roll]
Kp=1
Ki=0
Kd=1
Clamp=1
[Thrust]
Kp=.15
Ki=0
Kd=.02
Clamp=0
[E1Range]
Kp=.008
Ki=.0001
Kd=800
Clamp=4
[E2Range]
Kp=.004
Ki=0
Kd=400
Clamp=2
[F1Range]
Kp=.001
Ki=.00005
Kd=50
Clamp=1
[Oversteer]
Kp=.003
Ki=0
Kd=0
Clamp=0
[WaypointRange]
Kp=.005
Ki=0
Kd=0
Clamp=0
[Settings]
EngageRange=3500
LoiterRange=3500
MinFriendlyRange=500
Counter=0
Channel=0
WaypointRange=100
Speed=250
Tolerance=5
JerkComp=0.01
ShootNScoot=1
MissileTolerance=500
Waypoint=
RedirectTag=TargetRedirect
AllowRedirect=True
[Timing]
Travel=15
Lead=5
Shoot=45
FollowThrough=3
[Priority]
kExposure=0
kSize=1
kThreat=1";
        }

        // Display Manager Class
        public class DisplayManager
        {
            private string currentMode;
            private readonly List<string> debugInfo;
            private readonly StringBuilder displayContent;
            private bool hasWaypointDistance;
            private string performanceData;
            private string shieldInfo;
            private double shootAngle;
            private double shootDisplacement;
            private readonly List<string> statusInfo;
            private string targetInfo;
            private double waypointDistance;

            public DisplayManager()
            {
                displayContent = new StringBuilder();
                statusInfo = new List<string>();
                debugInfo = new List<string>();
                targetInfo = "None";
                currentMode = "Unknown";
                shieldInfo = "Unknown";
                hasWaypointDistance = false;
                shootAngle = 0;
                shootDisplacement = 0;
                performanceData = "No performance Information available!";
            }

            public void Clear()
            {
                statusInfo.Clear();
                debugInfo.Clear();
                hasWaypointDistance = false;
            }

            public void SetTargetInfo(string target)
            {
                targetInfo = target;
            }

            public void SetCurrentMode(string mode)
            {
                currentMode = mode;
            }

            public void SetShieldInfo(string shield)
            {
                shieldInfo = shield;
            }

            public void SetWaypointDistance(double distance)
            {
                waypointDistance = distance;
                hasWaypointDistance = true;
            }

            public void SetShootingData(double angle, double displacement)
            {
                shootAngle = angle;
                shootDisplacement = displacement;
            }

            public void SetPerformanceData(string perfData)
            {
                performanceData = perfData;
            }

            public void AddStatusInfo(string info)
            {
                statusInfo.Add(info);
            }

            public void AddDebugInfo(string info)
            {
                // Limit debug info to prevent spam and only add unique recent messages
                if (debugInfo.Count > 0 && debugInfo.Last() == info)
                    return; // Don't add duplicate consecutive messages

                debugInfo.Add(info);

                // Keep only the last 5 debug messages
                if (debugInfo.Count > 5)
                    debugInfo.RemoveAt(0);
            }

            public void UpdateDisplay()
            {
                displayContent.Clear();

                // Primary status information
                displayContent.AppendLine($"Target: {targetInfo}");
                displayContent.AppendLine($"Current Mode: {currentMode}");
                displayContent.AppendLine($"Shield: {shieldInfo}");

                // Waypoint information if available
                if (hasWaypointDistance) displayContent.AppendLine($"Waypoint Distance: {waypointDistance:N0}m");

                // Shooting data
                displayContent.AppendLine($"Angle: {shootAngle:N3}");
                displayContent.AppendLine($"Displacement: {shootDisplacement:N3}");

                // Additional status information
                foreach (var info in statusInfo) displayContent.AppendLine(info);

                // Debug information (only show a few recent ones to avoid spam)
                if (debugInfo.Count > 0)
                {
                    displayContent.AppendLine("\n=== DEBUG ===");
                    var debugCount = Math.Min(3, debugInfo.Count);
                    for (var i = debugInfo.Count - debugCount; i < debugInfo.Count; i++)
                        displayContent.AppendLine(debugInfo[i]);
                }

                // Performance data
                displayContent.AppendLine("\n=== PERFORMANCE ===");
                displayContent.Append(performanceData);
            }

            public string GetDisplayContent()
            {
                return displayContent.ToString();
            }
        }

        public class MySelector
        {
            private Vector3D CoT = Vector3D.Zero;

            private MyGridProgram Program;
            private readonly Vector3D ReferencePoint = Vector3D.Zero; // Changed from Center to ReferencePoint

            private List<MyTuple<double, double, double, double, MyDetectedEntityInfo>> vals =
                new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();

            public MySelector(double kExposure, double kSize, double kThreat, Vector3D referencePoint,
                MyGridProgram program)
            {
                KExposure = kExposure;
                KSize = kSize;
                KThreat = kThreat;
                ReferencePoint = referencePoint;
                Program = program;
            }

            public double KExposure { get; }
            public double KSize { get; }
            public double KThreat { get; }

            public void GetCoT(Dictionary<MyDetectedEntityInfo, float> targetList)
            {
                CoT = Vector3D.Zero;
                foreach (var target in targetList)
                    CoT += target.Key.Position;
                CoT = CoT / targetList.Count;
            }

            public double Scale(double inputMin, double inputMax, double input)
            {
                if (inputMin == inputMax)
                    return 0;
                var a = input - inputMin;
                var b = inputMax - inputMin;
                var c = a / b;
                return c;
            }

            public void GetValues(Dictionary<MyDetectedEntityInfo, float> targetList)
            {
                double exposure, size, threat, cd;
                vals?.Clear();
                vals = new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();
                foreach (var target in targetList)
                    if (target.Key.Relationship == MyRelationsBetweenPlayerAndBlock.Enemies)
                    {
                        exposure = (target.Key.Position - CoT).Length();
                        size = target.Key.BoundingBox.Volume;
                        threat = target.Value;
                        cd = (target.Key.Position - ReferencePoint).Length();
                        vals.Add(new MyTuple<double, double, double, double, MyDetectedEntityInfo>(exposure, size,
                            threat,
                            cd, target.Key));
                    }
            }

            public MyDetectedEntityInfo SelectTarget()
            {
                double maxexposure = 0, maxsize = 0, maxthreat = 0, maxcd = 0;
                double minexposure = 0, minsize = 0, minthreat = 0, mincd = 0;
                var first = true;
                foreach (var target in vals)
                    if (first)
                    {
                        maxexposure = target.Item1;
                        minexposure = target.Item1;
                        maxsize = target.Item2;
                        minsize = target.Item2;
                        maxthreat = target.Item3;
                        minthreat = target.Item3;
                        maxcd = target.Item4;
                        mincd = target.Item4;
                        first = false;
                    }
                    else
                    {
                        if (target.Item1 > maxexposure)
                            maxexposure = target.Item1;
                        if (target.Item2 > maxsize)
                            maxsize = target.Item2;
                        if (target.Item3 > maxthreat)
                            maxthreat = target.Item3;
                        if (target.Item4 > maxcd)
                            maxcd = target.Item4;

                        if (target.Item1 < minexposure)
                            minexposure = target.Item1;
                        if (target.Item2 < minsize)
                            minsize = target.Item2;
                        if (target.Item3 < minthreat)
                            minthreat = target.Item3;
                        if (target.Item4 < mincd)
                            mincd = target.Item4;
                    }

                double bestValue = -1;
                var bestTarget = new MyDetectedEntityInfo();
                foreach (var target in vals)
                {
                    var value =
                        Scale(minexposure, maxexposure, target.Item1) * KExposure +
                        Scale(minsize, maxsize, target.Item2) * KSize +
                        Scale(minthreat, maxthreat, target.Item3) * KThreat +
                        Scale(mincd, maxcd, target.Item4);
                    //Program.Echo(target.Item5.Name + " : " + value);
                    if (value > bestValue)
                    {
                        bestValue = value;
                        bestTarget = target.Item5;
                    }
                }

                return bestTarget;
            }
        }

        public class ThirdsTimer
        {
            public ThirdsTimer(int preset)
            {
                Acc = 0;
                Pre = preset;
            }

            public int Acc { get; private set; }
            public int Pre { get; }
            public bool TT { get; private set; }
            public bool Dn { get; private set; }
            public bool En { get; private set; }

            public bool Tick(bool enabled)
            {
                if (enabled)
                {
                    Acc++;
                    TT = true;
                    Dn = false;
                    En = true;
                }
                else
                {
                    Acc = 0;
                    TT = false;
                    Dn = false;
                    En = false;
                }

                if (Acc >= Pre)
                {
                    Dn = true;
                    TT = false;
                }

                return Dn;
            }

            public void Reset()
            {
                Acc = 0;
                Dn = false;
            }
        }

        public class StateRing
        {
            private readonly Dictionary<int, MyTuple<Action, Action, Action>> Actions;
            private int total;

            public StateRing()
            {
                ActionNames = new Dictionary<int, string>();
                Actions = new Dictionary<int, MyTuple<Action, Action, Action>>();
                State = 0;
            }

            public int State { get; private set; }
            public Dictionary<int, string> ActionNames { get; }

            public void Add(string name, Action setup, Action action, Action breakDown)
            {
                Actions.Add(total, new MyTuple<Action, Action, Action>(setup, action, breakDown));
                ActionNames.Add(total, name);
                total++;
            }

            public void Inc()
            {
                Actions[State].Item3?.Invoke();
                State++;
                if (State == Actions.Count)
                    State = 0;
                Actions[State].Item1?.Invoke();
            }

            public void Run()
            {
                Actions[State].Item2?.Invoke();
            }

            public void Run(string name)
            {
                var nameCode = ActionNames.Where(x => x.Value == name).First().Key;
                Actions[nameCode].Item2?.Invoke();
            }

            public void Start()
            {
                Actions[State].Item1?.Invoke();
            }

            public string Name()
            {
                return ActionNames[State];
            }
        }

        public class DroneCommsObject
        {
            private readonly string _broadcastTag = "";
            private readonly IMyIntergridCommunicationSystem _IGC;
            public List<string> Messages = new List<string>();

            public DroneCommsObject(string broadcastTag, IMyIntergridCommunicationSystem IGC)
            {
                _broadcastTag = broadcastTag;
                _IGC = IGC;
            }

            public string RecieveMessages()
            {
                //from Malware / Wicorel: IGC-Example-1-Simple-Echo-Example
                //update the list of messages, if the user only wants message 1 return that
                IMyBroadcastListener _myBroadcastListener;
                _myBroadcastListener = _IGC.RegisterBroadcastListener(_broadcastTag);
                _myBroadcastListener.SetMessageCallback(_broadcastTag);
                while (_myBroadcastListener.HasPendingMessage)
                {
                    var myIGCMessage = _myBroadcastListener.AcceptMessage();
                    if (myIGCMessage.Tag == _broadcastTag)
                        // This is our tag
                        if (myIGCMessage.Data is string)
                            if (myIGCMessage.Data.ToString() != "")
                                Messages.Add(myIGCMessage.Data.ToString());
                }

                if (Messages.Count > 0) return Messages.First();

                return "";
            }

            public void SendMessage(string _message)
            {
                //from Malware / Wicorel: IGC-Example-1-Simple-Echo-Example
                if (_message != "") _IGC.SendBroadcastMessage(_broadcastTag, _message);
            }

            public void ClearMessages()
            {
                Messages.Clear();
            }
        }

        public class MyThrustDriver
        {
            PI3D Thrust;
            List<IMyThrust> Thrusters = new List<IMyThrust>();
            public IMyRemoteControl ForwardBlock { get; private set; }
            public Vector3D Error { get; private set; }
            public Vector3D CurrentTarget { get; private set; }
            public Vector3D LastTarget { get; private set; }
            MyGridProgram Program;

            internal MyThrustDriver(PI3D thrust, IMyGridTerminalSystem gts, IMyRemoteControl forwardBlock,
                MyGridProgram program)
            {
                Thrust = thrust;
                gts.GetBlocksOfType(Thrusters);
                ForwardBlock = forwardBlock;
                Program = program;
            }

            internal void Load(Vector3D sp)
            {
                LastTarget = CurrentTarget;
                CurrentTarget = sp;
                var VelocityPv = ForwardBlock.GetShipVelocities().LinearVelocity;
                Error = VelocityPv - sp;
                Thrust.Load(Vector3D.Zero, Error);
            }

            internal void Run()
            {
                // Use the current target (updated every tick by movement control)
                Vector3D thrustVector = Thrust.Run();

                foreach (var thruster in Thrusters)
                {
                    double thrusterDot = Vector3D.Dot(thruster.WorldMatrix.Backward, thrustVector);
                    if (thrusterDot > 0)
                    {
                        thruster.ThrustOverridePercentage = (float)Math.Min(thrusterDot, 1.0);
                    }
                    else
                    {
                        thruster.ThrustOverridePercentage = 0f;
                    }
                }
            }
        }

        public class MyGyroDriver
        {
            PID Yaw, Pitch, Roll;
            List<IMyGyro> Gyros = new List<IMyGyro>();
            public IMyTerminalBlock ForwardBlock;
            public Vector3D CurrentTangent { get; private set; }
            public Vector3D CurrentNormal { get; private set; }
            public Vector3D LastTangent { get; private set; }
            public Vector3D LastNormal { get; private set; }
            MyGridProgram Program;

            public MyGyroDriver(PID yaw, PID pitch, PID roll, IMyGridTerminalSystem gts, IMyRemoteControl forwardBlock,
                MyGridProgram program)
            {
                Pitch = pitch;
                Yaw = yaw;
                Roll = roll;
                gts.GetBlocksOfType<IMyGyro>(Gyros);
                ForwardBlock = forwardBlock;
                Program = program;
            }

            public void ApplyGyroOverride(Vector3D rotationVec)
            {
                rotationVec.X = -rotationVec.X;
                var _rotationVec = rotationVec;
                var relativeRotationVec = Vector3D.TransformNormal(_rotationVec, ForwardBlock.WorldMatrix);

                foreach (var thisGyro in Gyros)
                {
                    var transformedRotationVec =
                        Vector3D.TransformNormal(relativeRotationVec, Matrix.Transpose(thisGyro.WorldMatrix));
                    thisGyro.Pitch = (float)MathHelper.Clamp(transformedRotationVec.X, -1f, 1f);
                    thisGyro.Yaw = (float)MathHelper.Clamp(transformedRotationVec.Y, -1f, 1f);
                    thisGyro.Roll = (float)MathHelper.Clamp(transformedRotationVec.Z, -1f, 1f);
                    thisGyro.GyroOverride = true;
                }
            }

            internal void Load(Vector3D tangentVector, Vector3D nearNormalVector)
            {
                LastTangent = CurrentTangent;
                LastNormal = CurrentNormal;
                CurrentTangent = tangentVector;
                CurrentNormal = nearNormalVector;

                Vector3D biTangentVector = Vector3D.Cross(tangentVector, nearNormalVector);
                var _normalVector = Vector3D.Cross(tangentVector, biTangentVector);
                Vector3D transformedTangent =
                    Vector3D.TransformNormal(tangentVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));
                Vector3D transformedNormal =
                    Vector3D.TransformNormal(_normalVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));

                double pitchError = Math.Atan(transformedTangent.Y);
                double yawError = Math.Atan(transformedTangent.X);
                double rollError = Math.Atan(transformedNormal.X);

                Yaw.Load(0, yawError);
                Pitch.Load(0, pitchError);
                Roll.Load(0, rollError);
            }

            internal void Run()
            {
                Vector3D gyroRpms = Vector3D.Zero;
                gyroRpms.X = Pitch.Run();
                gyroRpms.Y = Yaw.Run();
                gyroRpms.Z = Roll.Run();

                // Apply some smoothing to reduce jitter
                ApplyGyroOverride(gyroRpms);
            }
        }

        public class PID
        {
            private double error, last, acc, ac2;
            private MyGridProgram Program;

            public PID(MyIni ini, string name, MyGridProgram program)
            {
                Kp = ini.Get(name, "Kp").ToDouble();
                Ki = ini.Get(name, "Ki").ToDouble();
                Ki2 = ini.Get(name, "Ki2").ToDouble();
                Kd = ini.Get(name, "Kd").ToDouble();
                PosClamp = ini.Get(name, "Clamp").ToDouble();
                NegClamp = -ini.Get(name, "Clamp").ToDouble();
                Program = program;
            }

            public double Kp { get; }
            public double Ki { get; }
            public double Ki2 { get; }
            public double Kd { get; }
            public double PosClamp { get; }
            public double NegClamp { get; }
            public double Cv { get; private set; }

            public void Load(double sp, double pv)
            {
                if (double.IsInfinity(pv))
                    pv = 1000000;
                error = sp - pv;
                if (error > 1000000)
                    error = 1000000;
                else if (error < -1000000)
                    error = -1000000;
            }

            public double Run()
            {
                Cv = 0;
                Cv += error * Kp;
                Cv += acc * Ki;
                var dir = error * Kp - last;
                last = error * Kp;
                Cv += dir * Kd;
                if (Cv + (acc + error) * Ki > PosClamp && Ki != 0)
                {
                    acc = (PosClamp - Cv) / Ki;
                    return Cv + acc * Ki;
                }

                if (Cv + (acc + error) * Ki < NegClamp && Ki != 0)
                {
                    acc = (NegClamp - Cv) / Ki;
                    return Cv + acc * Ki;
                }

                acc += error;
                ac2 += acc;
                if (double.IsInfinity(acc) || double.IsNaN(acc))
                    acc = 0;
                return Cv + ac2 * Ki2;
            }

            public void Reset()
            {
                acc = 0;
                ac2 = 0;
                last = 0;
            }
        }

        public class PI3D
        {
            private Vector3D error, last, acc;
            private MyGridProgram Program;

            public PI3D(MyIni ini, string name, MyGridProgram program)
            {
                Kp = ini.Get(name, "Kp").ToDouble();
                Ki = ini.Get(name, "Ki").ToDouble();
                Kd = ini.Get(name, "Kd").ToDouble();
                Clamp = ini.Get(name, "Clamp").ToDouble();
                Program = program;
            }

            public double Kp { get; }
            public double Ki { get; }
            public double Kd { get; }
            public double Clamp { get; }
            public Vector3D Cv { get; private set; }

            public void Load(Vector3D sp, Vector3D pv)
            {
                error = sp - pv;
            }

            public Vector3D Run()
            {
                Cv = Vector3D.Zero;
                Cv += error * Kp;
                Cv += acc * Ki;
                var dir = error * Kp - last;
                last = error * Kp;
                Cv += dir * Kd;
                if (Cv.Length() > Clamp)
                    return Cv;
                acc += error;
                return Cv;
            }

            public void Reset()
            {
                acc = Vector3D.Zero;
            }
        }

        public class WcPbApi
        {
            private Func<IMyTerminalBlock, long, int, bool> _canShootTarget;
            private Func<IMyTerminalBlock, float> _currentPowerConsumption;
            private Action<IMyTerminalBlock, bool, int> _fireWeaponOnce;
            private Func<IMyTerminalBlock, int, string> _getActiveAmmo;

            public Func<long, int, MyDetectedEntityInfo> _getAiFocus;
            private Func<IMyTerminalBlock, int, int> _getAmmoCount;
            private Func<IMyTerminalBlock, IDictionary<string, int>, bool> _getBlockWeaponMap;
            private Func<long, float> _getConstructEffectiveDps;
            private Action<ICollection<MyDefinitionId>> _getCoreStaticLaunchers;
            private Action<ICollection<MyDefinitionId>> _getCoreTurrets;
            private Action<ICollection<MyDefinitionId>> _getCoreWeapons;
            private Func<IMyTerminalBlock, float> _getHeatLevel;
            private Func<MyDefinitionId, float> _getMaxPower;
            private Func<IMyTerminalBlock, int, float> _getMaxWeaponRange;

            private Action<IMyTerminalBlock,
                ICollection<MyDetectedEntityInfo>> _getObstructions;

            private Func<long, float> _getOptimalDps;
            private Func<IMyTerminalBlock, long> _getPlayerController;
            private Func<IMyTerminalBlock, long, int, Vector3D?> _getPredictedTargetPos;
            private Func<long, MyTuple<bool, int, int>> _getProjectilesLockedOn;

            private Func<ulong, MyTuple<Vector3D, Vector3D, float, float, long, string>> _getProjectileState;

            private Action<IMyTerminalBlock, IDictionary<MyDetectedEntityInfo, float>>
                _getSortedThreats;

            private Action<IMyTerminalBlock, IDictionary<long, MyDetectedEntityInfo>>
                _getSortedThreatsByID;

            private Func<IMyTerminalBlock, ICollection<string>, int, bool> _getTurretTargetTypes;
            private Func<IMyTerminalBlock, int, Matrix> _getWeaponAzimuthMatrix;
            private Func<IMyTerminalBlock, int, Matrix> _getWeaponElevationMatrix;
            private Func<IMyTerminalBlock, int, MyTuple<Vector3D, Vector3D>> _getWeaponScope;
            private Func<IMyTerminalBlock, int, MyDetectedEntityInfo> _getWeaponTarget;
            private Func<IMyTerminalBlock, bool> _hasCoreWeapon;
            private Func<long, bool> _hasGridAi;
            private Func<IMyTerminalBlock, MyTuple<bool, bool>> _isInRange;
            private Func<IMyTerminalBlock, long, int, bool> _isTargetAligned;

            private Func<IMyTerminalBlock, long, int, MyTuple<bool, Vector3D?>>
                _isTargetAlignedExtended;

            private Func<IMyTerminalBlock, long, bool, bool, bool> _isTargetValid;
            private Func<IMyTerminalBlock, int, bool, bool, bool> _isWeaponReadyToFire;
            private Action<IMyTerminalBlock, int, Action<int, bool>> _monitorEvents;

            private Action<IMyTerminalBlock, int, Action<long, int, ulong, long, Vector3D, bool>>
                _monitorProjectile;

            private Func<IMyTerminalBlock, long, bool> _releaseAiFocus;
            private Action<IMyTerminalBlock, int, string> _setActiveAmmo;
            private Func<IMyTerminalBlock, long, int, bool> _setAiFocus;
            private Action<IMyTerminalBlock, float> _setBlockTrackingRange;
            private Action<IMyTerminalBlock, ICollection<string>, int> _setTurretTargetTypes;
            private Action<IMyTerminalBlock, long, int> _setWeaponTarget;
            private Action<IMyTerminalBlock, bool, bool, int> _toggleWeaponFire;
            private Action<IMyTerminalBlock, int, Action<int, bool>> _unmonitorEvents;

            private Action<IMyTerminalBlock, int, Action<long, int, ulong, long, Vector3D, bool>>
                _unMonitorProjectile;

            // Descriptions made by Aristeas, with Sigmund Froid's https://steamcommunity.com/sharedfiles/filedetails/?id=2178802013 as a reference.
            // PR accepted after prolific begging by Aryx

            /// <summary>
            ///     Activates the WcPbAPI using <see cref="IMyTerminalBlock" /> <paramref name="pbBlock" />.
            /// </summary>
            /// <remarks>
            ///     Recommended to use 'Me' in <paramref name="pbBlock" /> for simplicity.
            /// </remarks>
            /// <param name="pbBlock"></param>
            /// <returns><see cref="true" />  if all methods assigned correctly, <see cref="false" />  otherwise</returns>
            /// <exception cref="Exception">Throws exception if WeaponCore is not present</exception>
            public bool Activate(IMyTerminalBlock pbBlock)
            {
                var dict = pbBlock.GetProperty("WcPbAPI")?.As<IReadOnlyDictionary<string, Delegate>>()
                    .GetValue(pbBlock);
                if (dict == null) throw new Exception("WcPbAPI failed to activate");
                return ApiAssign(dict);
            }

            /// <summary>
            ///     Bulk calls <see cref="AssignMethod" /> for all WcPbAPI methods.
            /// </summary>
            /// <remarks>
            ///     Not useful for most scripts, but is public nonetheless.
            /// </remarks>
            /// <param name="delegates"></param>
            /// <returns><see cref="true" />  if all methods assigned correctly, <see cref="false" />  otherwise</returns>
            public bool ApiAssign(IReadOnlyDictionary<string, Delegate> delegates)
            {
                if (delegates == null)
                    return false;

                AssignMethod(delegates, "GetCoreWeapons", ref _getCoreWeapons);
                AssignMethod(delegates, "GetCoreStaticLaunchers", ref _getCoreStaticLaunchers);
                AssignMethod(delegates, "GetCoreTurrets", ref _getCoreTurrets);
                AssignMethod(delegates, "GetBlockWeaponMap", ref _getBlockWeaponMap);
                AssignMethod(delegates, "GetProjectilesLockedOn", ref _getProjectilesLockedOn);
                AssignMethod(delegates, "GetSortedThreats", ref _getSortedThreats);
                AssignMethod(delegates, "GetSortedThreatsByID", ref _getSortedThreatsByID);
                AssignMethod(delegates, "GetObstructions", ref _getObstructions);
                AssignMethod(delegates, "GetAiFocus", ref _getAiFocus);
                AssignMethod(delegates, "SetAiFocus", ref _setAiFocus);
                AssignMethod(delegates, "ReleaseAiFocus", ref _releaseAiFocus);
                AssignMethod(delegates, "GetWeaponTarget", ref _getWeaponTarget);
                AssignMethod(delegates, "SetWeaponTarget", ref _setWeaponTarget);
                AssignMethod(delegates, "FireWeaponOnce", ref _fireWeaponOnce);
                AssignMethod(delegates, "ToggleWeaponFire", ref _toggleWeaponFire);
                AssignMethod(delegates, "IsWeaponReadyToFire", ref _isWeaponReadyToFire);
                AssignMethod(delegates, "GetMaxWeaponRange", ref _getMaxWeaponRange);
                AssignMethod(delegates, "GetTurretTargetTypes", ref _getTurretTargetTypes);
                AssignMethod(delegates, "SetTurretTargetTypes", ref _setTurretTargetTypes);
                AssignMethod(delegates, "SetBlockTrackingRange", ref _setBlockTrackingRange);
                AssignMethod(delegates, "IsTargetAligned", ref _isTargetAligned);
                AssignMethod(delegates, "IsTargetAlignedExtended", ref _isTargetAlignedExtended);
                AssignMethod(delegates, "CanShootTarget", ref _canShootTarget);
                AssignMethod(delegates, "GetPredictedTargetPosition", ref _getPredictedTargetPos);
                AssignMethod(delegates, "GetHeatLevel", ref _getHeatLevel);
                AssignMethod(delegates, "GetCurrentPower", ref _currentPowerConsumption);
                AssignMethod(delegates, "GetMaxPower", ref _getMaxPower);
                AssignMethod(delegates, "HasGridAi", ref _hasGridAi);
                AssignMethod(delegates, "HasCoreWeapon", ref _hasCoreWeapon);
                AssignMethod(delegates, "GetOptimalDps", ref _getOptimalDps);
                AssignMethod(delegates, "GetAmmoCount", ref _getAmmoCount);
                AssignMethod(delegates, "GetActiveAmmo", ref _getActiveAmmo);
                AssignMethod(delegates, "SetActiveAmmo", ref _setActiveAmmo);
                AssignMethod(delegates, "MonitorProjectile", ref _monitorProjectile);
                AssignMethod(delegates, "UnMonitorProjectile", ref _unMonitorProjectile);
                AssignMethod(delegates, "GetProjectileState", ref _getProjectileState);
                AssignMethod(delegates, "GetConstructEffectiveDps", ref _getConstructEffectiveDps);
                AssignMethod(delegates, "GetPlayerController", ref _getPlayerController);
                AssignMethod(delegates, "GetWeaponAzimuthMatrix", ref _getWeaponAzimuthMatrix);
                AssignMethod(delegates, "GetWeaponElevationMatrix", ref _getWeaponElevationMatrix);
                AssignMethod(delegates, "IsTargetValid", ref _isTargetValid);
                AssignMethod(delegates, "GetWeaponScope", ref _getWeaponScope);
                AssignMethod(delegates, "IsInRange", ref _isInRange);
                AssignMethod(delegates, "RegisterEventMonitor", ref _monitorEvents);
                AssignMethod(delegates, "UnRegisterEventMonitor", ref _unmonitorEvents);
                return true;
            }

            /// <summary>
            ///     Links method <paramref name="field" /> to internal API method of name <paramref name="name" />
            /// </summary>
            /// <remarks>
            ///     Not useful for most scripts, but is public nonetheless.
            /// </remarks>
            /// <typeparam name="T"></typeparam>
            /// <param name="delegates"></param>
            /// <param name="name"></param>
            /// <param name="field"></param>
            /// <exception cref="Exception"></exception>
            private void AssignMethod<T>(IReadOnlyDictionary<string, Delegate> delegates, string name, ref T field)
                where T : class
            {
                if (delegates == null)
                {
                    field = null;
                    return;
                }

                Delegate del;
                if (!delegates.TryGetValue(name, out del))
                    throw new Exception($"{GetType().Name} :: Couldn't find {name} delegate of type {typeof(T)}");

                field = del as T;
                if (field == null)
                    throw new Exception(
                        $"{GetType().Name} :: Delegate {name} is not type {typeof(T)}, instead it's: {del.GetType()}");
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with <see cref="MyDefinitionId" /> of all loaded WeaponCore weapons.
            /// </summary>
            /// <param name="collection"></param>
            /// <seealso cref="GetAllCoreStaticLaunchers" />
            /// <seealso cref="GetAllCoreTurrets" />
            public void GetAllCoreWeapons(ICollection<MyDefinitionId> collection)
            {
                _getCoreWeapons?.Invoke(collection);
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with <see cref="MyDefinitionId" /> of all loaded WeaponCore fixed weapons.
            /// </summary>
            /// <param name="collection"></param>
            /// <seealso cref="GetAllCoreWeapons" />
            /// <seealso cref="GetAllCoreTurrets" />
            public void GetAllCoreStaticLaunchers(ICollection<MyDefinitionId> collection)
            {
                _getCoreStaticLaunchers?.Invoke(collection);
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with <see cref="MyDefinitionId" /> of all loaded WeaponCore turret
            ///     weapons.
            /// </summary>
            /// <param name="collection"></param>
            /// <seealso cref="GetAllCoreWeapons" />
            /// <seealso cref="GetAllCoreStaticLaunchers" />
            public void GetAllCoreTurrets(ICollection<MyDefinitionId> collection)
            {
                _getCoreTurrets?.Invoke(collection);
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with <see cref="IDictionary{String, Int32}" /> of contents:
            ///     <list type="bullet">
            ///         <item>Key: Name of weapon.</item>
            ///         <item>Value: ID of weapon within <paramref name="weaponBlock" />.</item>
            ///     </list>
            /// </summary>
            /// <param name="weaponBlock"></param>
            /// <param name="collection"></param>
            /// <returns></returns>
            public bool GetBlockWeaponMap(IMyTerminalBlock weaponBlock,
                IDictionary<string, int> collection)
            {
                return _getBlockWeaponMap?.Invoke(weaponBlock, collection) ?? false;
            }

            /// <summary>
            ///     Returns a <see cref="MyTuple{bool, int, int}" /> containing information about projectiles targeting
            ///     <paramref name="victim" />.
            /// </summary>
            /// <param name="victim"></param>
            /// <returns>
            ///     <see cref="MyTuple{bool, int, int}" /> with contents:
            ///     <list type="number">
            ///         <item><see cref="bool" /> Is being locked?</item>
            ///         <item><see cref="int" /> Number of locked projectiles.</item>
            ///         <item><see cref="int" /> Time (in ticks) locked.</item>
            ///     </list>
            /// </returns>
            public MyTuple<bool, int, int> GetProjectilesLockedOn(long victim)
            {
                return _getProjectilesLockedOn?.Invoke(victim) ?? new MyTuple<bool, int, int>();
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with contents:
            ///     <list type="bullet">
            ///         <item>
            ///             Key: Hostile <see cref="MyDetectedEntityInfo" /> within targeting range of <paramref name="pBlock" />'s
            ///             grid
            ///         </item>
            ///         <item>Value: Threat level of Key</item>
            ///     </list>
            /// </summary>
            /// <param name="pBlock"></param>
            /// <param name="collection"></param>
            public void GetSortedThreats(IMyTerminalBlock pBlock,
                IDictionary<MyDetectedEntityInfo, float> collection)
            {
                _getSortedThreats?.Invoke(pBlock, collection);
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with contents:
            ///     <list type="bullet">
            ///         <item>Key: Entity ID</item>
            ///         <item>
            ///             Value: Hostile <see cref="MyDetectedEntityInfo" /> within targeting range of <paramref name="pBlock" />'s
            ///             grid
            ///         </item>
            ///     </list>
            /// </summary>
            /// <param name="pBlock"></param>
            /// <param name="collection"></param>
            public void GetSortedThreatsByID(IMyTerminalBlock pBlock,
                IDictionary<long, MyDetectedEntityInfo> collection)
            {
                _getSortedThreatsByID?.Invoke(pBlock, collection);
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with contents:
            ///     <list type="bullet">
            ///         <item>
            ///             Friendly <see cref="MyDetectedEntityInfo" /> within targeting range of <paramref name="pBlock" />'s
            ///             <see cref="IMyCubeGrid" />
            ///         </item>
            ///     </list>
            /// </summary>
            /// <param name="pBlock"></param>
            /// <param name="collection"></param>
            public void GetObstructions(IMyTerminalBlock pBlock,
                ICollection<MyDetectedEntityInfo> collection)
            {
                _getObstructions?.Invoke(pBlock, collection);
            }

            /// <summary>
            ///     Returns the GridAi Target with priority <paramref name="priority" /> of <see cref="IMyCubeGrid" /> with EntityID
            ///     <paramref name="shooter" />.
            /// </summary>
            /// <remarks>
            ///     If the grid is valid but does not have a target, an empty <see cref="MyDetectedEntityInfo" /> is returned.
            ///     <para>
            ///         Default <paramref name="priority" /> = 0 returns the player-selected target.
            ///     </para>
            /// </remarks>
            /// <param name="shooter"></param>
            /// <param name="priority"></param>
            /// <returns>
            ///     Nullable <see cref="MyDetectedEntityInfo" />. Null if <paramref name="shooter" /> does not exist or lacks
            ///     GridAi.
            /// </returns>
            public MyDetectedEntityInfo? GetAiFocus(long shooter, int priority = 0)
            {
                return _getAiFocus?.Invoke(shooter, priority);
            }

            /// <summary>
            ///     Sets the GridAi Target of <paramref name="pBlock" />'s <see cref="IMyCubeGrid" /> to EntityID
            ///     <paramref name="target" />.
            /// </summary>
            /// <remarks>
            ///     Default <paramref name="priority" /> = 0 sets the player-visible target.
            /// </remarks>
            /// <param name="pBlock"></param>
            /// <param name="target"></param>
            /// <param name="priority"></param>
            /// <returns><see cref="true" />  if successful, <see cref="false" />  otherwise.</returns>
            public bool SetAiFocus(IMyTerminalBlock pBlock, long target, int priority = 0)
            {
                return _setAiFocus?.Invoke(pBlock, target, priority) ?? false;
            }

            /// <summary>
            ///     Unsets the GridAi Target of <paramref name="pBlock" />'s <see cref="IMyCubeGrid" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="playerId" /> may be set to 0.
            /// </remarks>
            /// <param name="pBlock"></param>
            /// <param name="playerId"></param>
            /// <returns><see cref="true" />  if successful, <see cref="false" />  otherwise.</returns>
            public bool ReleaseAiFocus(IMyTerminalBlock pBlock, long playerId)
            {
                return _releaseAiFocus?.Invoke(pBlock, playerId) ?? false;
            }

            /// <summary>
            ///     Returns the WeaponAi target of <paramref name="weaponId" /> on <paramref name="weapon" />.
            /// </summary>
            /// <remarks>
            ///     Seems to always return null for static weapons.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns>Nullable <see cref="MyDetectedEntityInfo" />.</returns>
            public MyDetectedEntityInfo? GetWeaponTarget(IMyTerminalBlock weapon,
                int weaponId = 0)
            {
                return _getWeaponTarget?.Invoke(weapon, weaponId);
            }

            /// <summary>
            ///     Sets the WeaponAi target of <paramref name="weaponId" /> on <paramref name="weapon" /> to EntityID
            ///     <paramref name="target" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="target"></param>
            /// <param name="weaponId"></param>
            public void SetWeaponTarget(IMyTerminalBlock weapon, long target, int weaponId = 0)
            {
                _setWeaponTarget?.Invoke(weapon, target, weaponId);
            }

            /// <summary>
            ///     (DEPRECATED, use ToggleWeaponFire) Fires <paramref name="weaponId" /> on <paramref name="weapon" /> once.
            /// </summary>
            /// <remarks>
            ///     <paramref name="allWeapons" /> uses all weapons on <paramref name="weapon" />.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="allWeapons"></param>
            /// <param name="weaponId"></param>
            public void FireWeaponOnce(IMyTerminalBlock weapon, bool allWeapons = true,
                int weaponId = 0)
            {
                _fireWeaponOnce?.Invoke(weapon, allWeapons, weaponId);
            }

            /// <summary>
            ///     Sets the Shoot On/Off toggle of <paramref name="weaponId" /> on <paramref name="weapon" /> to <see cref="bool" />
            ///     <paramref name="on" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="allWeapons" /> uses all weapons on <paramref name="weapon" />.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="on"></param>
            /// <param name="allWeapons"></param>
            /// <param name="weaponId"></param>
            public void ToggleWeaponFire(IMyTerminalBlock weapon, bool on, bool allWeapons,
                int weaponId = 0)
            {
                _toggleWeaponFire?.Invoke(weapon, on, allWeapons, weaponId);
            }

            /// <summary>
            ///     Returns whether or not <paramref name="weaponId" /> on <paramref name="weapon" /> is ready to fire.
            /// </summary>
            /// <remarks>
            ///     <paramref name="anyWeaponReady" /> uses all weapons on <paramref name="weapon" />.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <param name="anyWeaponReady"></param>
            /// <param name="shootReady"></param>
            /// <returns><see cref="true" /> if ready to fire, <see cref="false" /> otherwise.</returns>
            public bool IsWeaponReadyToFire(IMyTerminalBlock weapon, int weaponId = 0,
                bool anyWeaponReady = true,
                bool shootReady = false)
            {
                return _isWeaponReadyToFire?.Invoke(weapon, weaponId, anyWeaponReady, shootReady) ?? false;
            }

            /// <summary>
            ///     Returns the current Aiming Radius of <paramref name="weaponId" /> on <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns><see cref="float" /> range in meters.</returns>
            public float GetMaxWeaponRange(IMyTerminalBlock weapon, int weaponId)
            {
                return _getMaxWeaponRange?.Invoke(weapon, weaponId) ?? 0f;
            }

            /// <summary>
            ///     Populates <paramref name="collection" /> with contents:
            ///     <list type="bullet">
            ///         <item>
            ///             <see cref="string" /> Allowed target type name for <paramref name="weaponId" /> on
            ///             <paramref name="weapon" />.
            ///         </item>
            ///     </list>
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="collection"></param>
            /// <param name="weaponId"></param>
            /// <returns>true if <paramref name="weaponId" /> and <paramref name="weapon" /> are valid, false otherwise.</returns>
            public bool GetTurretTargetTypes(IMyTerminalBlock weapon, IList<string> collection,
                int weaponId = 0)
            {
                return _getTurretTargetTypes?.Invoke(weapon, collection, weaponId) ?? false;
            }

            /// <summary>
            ///     Sets allowed target types for <paramref name="weaponId" /> on <paramref name="weapon" /> to
            ///     <paramref name="collection" />.
            /// </summary>
            /// <remarks>
            ///     Invalid target types are ignored.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="collection"></param>
            /// <param name="weaponId"></param>
            public void SetTurretTargetTypes(IMyTerminalBlock weapon, IList<string> collection,
                int weaponId = 0)
            {
                _setTurretTargetTypes?.Invoke(weapon, collection, weaponId);
            }

            /// <summary>
            ///     Sets the current Aiming Range of <paramref name="weapon" /> to <paramref name="range" />.
            /// </summary>
            /// <remarks>
            ///     Values over the maximum possible Aiming Range of <paramref name="weapon" /> will set it to the maximum possible.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="range"></param>
            public void SetBlockTrackingRange(IMyTerminalBlock weapon, float range)
            {
                _setBlockTrackingRange?.Invoke(weapon, range);
            }

            /// <summary>
            ///     Returns whether or not <paramref name="weaponId" /> on <paramref name="weapon" /> is aligned with EntityID
            ///     <paramref name="targetEnt" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="targetEnt"></param>
            /// <param name="weaponId"></param>
            /// <returns>true if aligned and valid, false otherwise.</returns>
            public bool IsTargetAligned(IMyTerminalBlock weapon, long targetEnt, int weaponId)
            {
                return _isTargetAligned?.Invoke(weapon, targetEnt, weaponId) ?? false;
            }

            /// <summary>
            ///     Returns whether or not <paramref name="weaponId" /> on <paramref name="weapon" /> is aligned with EntityID
            ///     <paramref name="targetEnt" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="targetEnt"></param>
            /// <param name="weaponId"></param>
            /// <returns>
            ///     <see cref="MyTuple{bool, Vector3D}" /> with contents:
            ///     <list type="number">
            ///         <item><see cref="bool" /> Is aligned? False if invalid.</item>
            ///         <item><see cref="Vector3D" /> Position of target. Null if invalid.</item>
            ///     </list>
            /// </returns>
            public MyTuple<bool, Vector3D?> IsTargetAlignedExtended(IMyTerminalBlock weapon,
                long targetEnt, int weaponId)
            {
                return _isTargetAlignedExtended?.Invoke(weapon, targetEnt, weaponId) ?? new MyTuple<bool, Vector3D?>();
            }

            /// <summary>
            ///     Returns whether or not <paramref name="weaponId" /> on <paramref name="weapon" /> is aligned with EntityID
            ///     <paramref name="targetEnt" />.
            /// </summary>
            /// <remarks>
            ///     Like <see cref="IsTargetAligned" />, but takes target velocity and acceleration into account.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="targetEnt"></param>
            /// <param name="weaponId"></param>
            /// <returns>true if aligned and valid, false otherwise</returns>
            public bool CanShootTarget(IMyTerminalBlock weapon, long targetEnt, int weaponId)
            {
                return _canShootTarget?.Invoke(weapon, targetEnt, weaponId) ?? false;
            }

            /// <summary>
            ///     Returns the lead position of <paramref name="weaponId" /> on <paramref name="weapon" />, with target EntityId
            ///     <paramref name="targetEnt" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="targetEnt"></param>
            /// <param name="weaponId"></param>
            /// <returns>Nullable <see cref="Vector3D" /> target lead position. Null if target or weapon invalid.</returns>
            public Vector3D? GetPredictedTargetPosition(IMyTerminalBlock weapon, long targetEnt,
                int weaponId)
            {
                return _getPredictedTargetPos?.Invoke(weapon, targetEnt, weaponId) ?? null;
            }

            /// <summary>
            ///     Returns the heat level of <paramref name="weapon" />.
            /// </summary>
            /// <remarks>
            ///     If <paramref name="weapon" /> is invalid or does not have heat, returns 0f. Heat may exceed 1.0f in case of
            ///     overheat.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <returns><see cref="float" /> heat as percentage between 0.0f and 1.0f</returns>
            public float GetHeatLevel(IMyTerminalBlock weapon)
            {
                return _getHeatLevel?.Invoke(weapon) ?? 0f;
            }

            /// <summary>
            ///     Returns current power consumption of <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <returns><see cref="float" /> Power in MW</returns>
            public float GetCurrentPower(IMyTerminalBlock weapon)
            {
                return _currentPowerConsumption?.Invoke(weapon) ?? 0f;
            }

            /// <summary>
            ///     Returns maximum power consumption of <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <returns><see cref="float" /> Power in MW</returns>
            public float GetMaxPower(MyDefinitionId weaponDef)
            {
                return _getMaxPower?.Invoke(weaponDef) ?? 0f;
            }

            /// <summary>
            ///     Returns whether or not EntityId <paramref name="entity" /> has a GridAi.
            /// </summary>
            /// <param name="entity"></param>
            /// <returns>true if GridAi present, false otherwise.</returns>
            public bool HasGridAi(long entity)
            {
                return _hasGridAi?.Invoke(entity) ?? false;
            }

            /// <summary>
            ///     Returns whether or not <see cref="IMyTerminalBlock" /> <paramref name="weapon" /> has a WeaponCore weapon.
            /// </summary>
            /// <param name="entity"></param>
            /// <returns>true if weapon present, false otherwise.</returns>
            public bool HasCoreWeapon(IMyTerminalBlock weapon)
            {
                return _hasCoreWeapon?.Invoke(weapon) ?? false;
            }

            /// <summary>
            ///     Returns the total optimal DPS of <see cref="IMyCubeGrid" /> with EntityId <paramref name="entity" />.
            /// </summary>
            /// <param name="entity"></param>
            /// <returns><see cref="float" /> DPS.</returns>
            public float GetOptimalDps(long entity)
            {
                return _getOptimalDps?.Invoke(entity) ?? 0f;
            }

            /// <summary>
            ///     Returns the active ammo name of <paramref name="weaponId" /> on <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns><see cref="string" /> AmmoName</returns>
            public string GetActiveAmmo(IMyTerminalBlock weapon, int weaponId)
            {
                return _getActiveAmmo?.Invoke(weapon, weaponId) ?? null;
            }

            /// <summary>
            ///     Returns the current amount of ammo the weapon has internally (loaded, not inventory) <paramref name="weaponId" />
            ///     on <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns><see cref="int" /> Current ammo </returns>
            public string GetAmmoCount(IMyTerminalBlock weapon, int weaponId)
            {
                return _getActiveAmmo?.Invoke(weapon, weaponId) ?? null;
            }

            /// <summary>
            ///     Sets the active ammo name of <paramref name="weaponId" /> on <paramref name="weapon" /> to <see cref="string" />
            ///     <paramref name="ammoType" />.
            /// </summary>
            /// <remarks>
            ///     Does nothing if <paramref name="ammoType" /> is invalid.
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            public void SetActiveAmmo(IMyTerminalBlock weapon, int weaponId, string ammoType)
            {
                _setActiveAmmo?.Invoke(weapon, weaponId, ammoType);
            }

            /// <summary>
            ///     Assigns projectile callback <paramref name="action" /> to <paramref name="weaponId" /> on
            ///     <paramref name="weapon" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="action" /> has parameters:
            ///     <list type="number">
            ///         <item><see cref="long" /> Parent weapon EntityId?</item>
            ///         <item><see cref="int" /> Parent weapon partId</item>
            ///         <item><see cref="ulong" /> Projectile EntityId</item>
            ///         <item><see cref="long" /> Target EntityId</item>
            ///         <item><see cref="Vector3D" /> ProjectilePosition if active, LastHit if destroyed</item>
            ///         <item><see cref="bool" /> ProjectileExists?</item>
            ///     </list>
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <param name="action"></param>
            public void MonitorProjectileCallback(IMyTerminalBlock weapon, int weaponId,
                Action<long, int, ulong, long, Vector3D, bool> action)
            {
                _monitorProjectile?.Invoke(weapon, weaponId, action);
            }

            /// <summary>
            ///     Unassigns projectile callback <paramref name="action" /> to <paramref name="weaponId" /> on
            ///     <paramref name="weapon" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="action" /> has parameters:
            ///     <list type="number">
            ///         <item><see cref="long" /> Parent weapon EntityId?</item>
            ///         <item><see cref="int" /> Parent weapon partId</item>
            ///         <item><see cref="ulong" /> Projectile EntityId</item>
            ///         <item><see cref="long" /> Target EntityId</item>
            ///         <item><see cref="Vector3D" /> ProjectilePosition if active, LastHit if destroyed</item>
            ///         <item><see cref="bool" /> ProjectileExists?</item>
            ///     </list>
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <param name="action"></param>
            public void UnMonitorProjectileCallback(IMyTerminalBlock weapon, int weaponId,
                Action<long, int, ulong, long, Vector3D, bool> action)
            {
                _unMonitorProjectile?.Invoke(weapon, weaponId, action);
            }

            /// <summary>
            ///     Returns ProjectileState of <paramref name="projectileId" />.
            /// </summary>
            /// <param name="projectileId"></param>
            /// <returns>
            ///     <see cref="MyTuple{Vector3D, Vector3D, float, float, long, string}" /> with contents:
            ///     <list type="number">
            ///         <item><see cref="Vector3D" /> Position</item>
            ///         <item><see cref="Vector3D" /> Velocity</item>
            ///         <item><see cref="float" /> BaseDamagePool</item>
            ///         <item><see cref="float" /> BaseHealthPool</item>
            ///         <item><see cref="long" /> Target EntityId</item>
            ///         <item><see cref="string" /> AmmoRound Name</item>
            ///     </list>
            /// </returns>
            public MyTuple<Vector3D, Vector3D, float, float, long, string> GetProjectileState(ulong projectileId)
            {
                return _getProjectileState?.Invoke(projectileId) ??
                       new MyTuple<Vector3D, Vector3D, float, float, long, string>();
            }

            /// <summary>
            ///     Returns the total effective DPS of <see cref="IMyCubeGrid" /> with EntityId <paramref name="entity" />.
            /// </summary>
            /// <param name="entity"></param>
            /// <returns><see cref="float" /> DPS.</returns>
            public float GetConstructEffectiveDps(long entity)
            {
                return _getConstructEffectiveDps?.Invoke(entity) ?? 0f;
            }

            /// <summary>
            ///     Returns the Id of <paramref name="weapon" />'s controlling player.
            /// </summary>
            /// <param name="weapon"></param>
            /// <returns><see cref="long" /> PlayerId. -1 if invalid or uncontrolled.</returns>
            public long GetPlayerController(IMyTerminalBlock weapon)
            {
                return _getPlayerController?.Invoke(weapon) ?? -1;
            }

            /// <summary>
            ///     Returns the rotation matrix of <paramref name="weaponId" /> on <paramref name="weapon" />'s azimuth part.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns><see cref="Matrix" /> AzimuthMatrix</returns>
            public Matrix GetWeaponAzimuthMatrix(IMyTerminalBlock weapon, int weaponId)
            {
                return _getWeaponAzimuthMatrix?.Invoke(weapon, weaponId) ?? Matrix.Zero;
            }

            /// <summary>
            ///     Returns the rotation matrix of <paramref name="weaponId" /> on <paramref name="weapon" />'s elevation part.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns><see cref="Matrix" /> ElevationMatrix</returns>
            public Matrix GetWeaponElevationMatrix(IMyTerminalBlock weapon, int weaponId)
            {
                return _getWeaponElevationMatrix?.Invoke(weapon, weaponId) ?? Matrix.Zero;
            }

            /// <summary>
            ///     Returns whether or not <paramref name="targetId" /> is a valid target for <paramref name="weapon" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="onlyThreats" /> will return false if <paramref name="targetId" />'s threat score is zero.
            ///     <para><paramref name="checkRelations" /> will return false if <paramref name="targetId" /> is non-hostile.</para>
            /// </remarks>
            /// <param name="weapon"></param>
            /// <param name="targetId"></param>
            /// <param name="onlyThreats"></param>
            /// <param name="checkRelations"></param>
            /// <returns></returns>
            public bool IsTargetValid(IMyTerminalBlock weapon, long targetId, bool onlyThreats,
                bool checkRelations)
            {
                return _isTargetValid?.Invoke(weapon, targetId, onlyThreats, checkRelations) ?? false;
            }

            /// <summary>
            ///     Returns scope information of <paramref name="weaponId" /> on <paramref name="weapon" />.
            /// </summary>
            /// <param name="weapon"></param>
            /// <param name="weaponId"></param>
            /// <returns>
            ///     <see cref="MyTuple{Vector3D, Vector3D}" /> with contents:
            ///     <list type="number">
            ///         <item><see cref="Vector3D" /> Position</item>
            ///         <item><see cref="Vector3D" /> Direction</item>
            ///     </list>
            /// </returns>
            public MyTuple<Vector3D, Vector3D> GetWeaponScope(IMyTerminalBlock weapon,
                int weaponId)
            {
                return _getWeaponScope?.Invoke(weapon, weaponId) ?? new MyTuple<Vector3D, Vector3D>();
            }

            // terminalBlock, Threat, Other, Something 
            /// <summary>
            ///     Returns whether or not <paramref name="block" />'s <see cref="IMyCubeGrid" />'s GridAi's PrimaryTarget is in range.
            /// </summary>
            /// <remarks>
            ///     The second value in the returned <see cref="MyTuple" /> might be legacy from when players could select two targets.
            /// </remarks>
            /// <param name="block"></param>
            /// <returns>
            ///     <see cref="MyTuple{bool, bool}" /> with contents:
            ///     <list type="number">
            ///         <item><see cref="bool" /> PrimaryTarget In Range?</item>
            ///         <item><see cref="bool" /> OtherTarget In Range?</item>
            ///     </list>
            /// </returns>
            public MyTuple<bool, bool> IsInRange(IMyTerminalBlock block)
            {
                return _isInRange?.Invoke(block) ?? new MyTuple<bool, bool>();
            }

            /// <summary>
            ///     Adds event monitor <paramref name="action" /> to weapon <paramref name="partId" /> on <paramref name="entity" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="action" /> has parameters:
            ///     <list type="number">
            ///         <item><see cref="int" /> State</item>
            ///         <item><see cref="bool" /> Active</item>
            ///     </list>
            ///     <para>
            ///         List of event triggers:<br />
            ///         0  Reloading<br />
            ///         1  Firing<br />
            ///         2  Tracking<br />
            ///         3  Overheated<br />
            ///         4  TurnOn<br />
            ///         5  TurnOff<br />
            ///         6  BurstReload<br />
            ///         7  NoMagsToLoad<br />
            ///         8  PreFire<br />
            ///         9  EmptyOnGameLoad<br />
            ///         10 StopFiring<br />
            ///         11 StopTracking<br />
            ///         12 LockDelay<br />
            ///         13 Init<br />
            ///         14 Homing<br />
            ///         15 TargetAligned<br />
            ///         16 WhileOn<br />
            ///         17 TargetRanged100<br />
            ///         18 TargetRanged75<br />
            ///         19 TargetRanged50<br />
            ///         20 TargetRanged25
            ///     </para>
            /// </remarks>
            /// <param name="entity"></param>
            /// <param name="partId"></param>
            /// <param name="action"></param>
            public void MonitorEvents(IMyTerminalBlock entity, int partId,
                Action<int, bool> action)
            {
                _monitorEvents?.Invoke(entity, partId, action);
            }

            /// <summary>
            ///     Removes event monitor <paramref name="action" /> from weapon <paramref name="partId" /> on
            ///     <paramref name="entity" />.
            /// </summary>
            /// <remarks>
            ///     <paramref name="action" /> has parameters:
            ///     <list type="number">
            ///         <item><see cref="int" /> State</item>
            ///         <item><see cref="bool" /> Active</item>
            ///     </list>
            /// </remarks>
            /// <param name="entity"></param>
            /// <param name="partId"></param>
            /// <param name="action"></param>
            public void UnMonitorEvents(IMyTerminalBlock entity, int partId,
                Action<int, bool> action)
            {
                _unmonitorEvents?.Invoke(entity, partId, action);
            }
        }

        internal class ShPbApi
        {
            private readonly
                Func<IMyTerminalBlock, IMyEntity, bool, bool>
                _entityBypass;

            private readonly Func<IMyTerminalBlock, long, bool, bool> _entityBypassPb;
            private readonly Func<IMyTerminalBlock, float> _getCharge;
            private readonly Func<IMyTerminalBlock, float> _getChargeRate;
            private readonly Func<Vector3D, IMyTerminalBlock> _getClosestShield;
            private readonly Func<IMyTerminalBlock, Vector3D, Vector3D?> _getClosestShieldPoint;
            private readonly Func<IMyTerminalBlock, Vector3D, double> _getDistanceToShield;
            private readonly Func<IMyTerminalBlock, float> _getMaxCharge;
            private readonly Func<IMyTerminalBlock, float> _getMaxHpCap;
            private readonly Func<IMyTerminalBlock, float> _getPowerCap;
            private readonly Func<IMyTerminalBlock, float> _getPowerUsed;

            private readonly Func<IMyEntity, IMyTerminalBlock>
                _getShieldBlock;

            private readonly Func<IMyTerminalBlock, int> _getShieldHeat;
            private readonly Func<IMyTerminalBlock, float> _getShieldPercent;

            // Fields below do not require SetActiveShield to be defined first.
            private readonly Func<IMyCubeGrid, bool> _gridHasShield;
            private readonly Func<IMyCubeGrid, bool> _gridShieldOnline;
            private readonly Func<IMyTerminalBlock, int> _hpToChargeRatio;

            private readonly Func<IMyTerminalBlock, bool> _isShieldBlock;
            private readonly Func<IMyTerminalBlock, bool> _isShieldUp;
            private readonly Func<IMyTerminalBlock, LineD, Vector3D?> _lineIntersectShield;
            private readonly Func<IMyTerminalBlock, Vector3D, bool> _pointInShield;
            private readonly Func<IMyEntity, bool> _protectedByShield;

            private readonly Func<IMyTerminalBlock, RayD, Vector3D?> _rayIntersectShield;
            private readonly Func<IMyTerminalBlock, string> _shieldStatus;
            private IMyTerminalBlock _block;

            public ShPbApi(IMyTerminalBlock block)
            {
                _block = block;
                var delegates = _block.GetProperty("DefenseSystemsPbAPI")?.As<IReadOnlyDictionary<string, Delegate>>()
                    .GetValue(_block);
                if (delegates == null) return;

                _rayIntersectShield =
                    (Func<IMyTerminalBlock, RayD, Vector3D?>)delegates["RayIntersectShield"];
                _lineIntersectShield =
                    (Func<IMyTerminalBlock, LineD, Vector3D?>)delegates["LineIntersectShield"];
                _pointInShield =
                    (Func<IMyTerminalBlock, Vector3D, bool>)delegates["PointInShield"];
                _getShieldPercent = (Func<IMyTerminalBlock, float>)delegates["GetShieldPercent"];
                _getShieldHeat = (Func<IMyTerminalBlock, int>)delegates["GetShieldHeat"];
                _getChargeRate = (Func<IMyTerminalBlock, float>)delegates["GetChargeRate"];
                _hpToChargeRatio = (Func<IMyTerminalBlock, int>)delegates["HpToChargeRatio"];
                _getMaxCharge = (Func<IMyTerminalBlock, float>)delegates["GetMaxCharge"];
                _getCharge = (Func<IMyTerminalBlock, float>)delegates["GetCharge"];
                _getPowerUsed = (Func<IMyTerminalBlock, float>)delegates["GetPowerUsed"];
                _getPowerCap = (Func<IMyTerminalBlock, float>)delegates["GetPowerCap"];
                _getMaxHpCap = (Func<IMyTerminalBlock, float>)delegates["GetMaxHpCap"];
                _isShieldUp = (Func<IMyTerminalBlock, bool>)delegates["IsShieldUp"];
                _shieldStatus = (Func<IMyTerminalBlock, string>)delegates["ShieldStatus"];
                _entityBypass =
                    (Func<IMyTerminalBlock, IMyEntity, bool, bool>)
                    delegates["EntityBypass"];
                _entityBypassPb =
                    (Func<IMyTerminalBlock, long, bool, bool>)delegates["EntityBypassPb"];
                _gridHasShield = (Func<IMyCubeGrid, bool>)delegates["GridHasShield"];
                _gridShieldOnline = (Func<IMyCubeGrid, bool>)delegates["GridShieldOnline"];
                _protectedByShield = (Func<IMyEntity, bool>)delegates["ProtectedByShield"];
                _getShieldBlock =
                    (Func<IMyEntity, IMyTerminalBlock>)delegates[
                        "GetShieldBlock"];
                _isShieldBlock = (Func<IMyTerminalBlock, bool>)delegates["IsShieldBlock"];
                _getClosestShield =
                    (Func<Vector3D, IMyTerminalBlock>)delegates["GetClosestShield"];
                _getDistanceToShield =
                    (Func<IMyTerminalBlock, Vector3D, double>)delegates["GetDistanceToShield"];
                _getClosestShieldPoint =
                    (Func<IMyTerminalBlock, Vector3D, Vector3D?>)delegates[
                        "GetClosestShieldPoint"];

                if (!IsShieldBlock()) _block = GetShieldBlock(_block.CubeGrid) ?? _block;
            }

            public void SetActiveShield(IMyTerminalBlock block)
            {
                _block = block;
                // AutoSet to TapiFrontend(block) if shield exists on grid.
            }

            public Vector3D? RayIntersectShield(RayD ray)
            {
                return _rayIntersectShield?.Invoke(_block, ray) ?? null;
            }

            public Vector3D? LineIntersectShield(LineD line)
            {
                return _lineIntersectShield?.Invoke(_block, line) ?? null;
            }

            public bool PointInShield(Vector3D pos)
            {
                return _pointInShield?.Invoke(_block, pos) ?? false;
            }

            public float GetShieldPercent()
            {
                return _getShieldPercent?.Invoke(_block) ?? -1;
            }

            public int GetShieldHeat()
            {
                return _getShieldHeat?.Invoke(_block) ?? -1;
            }

            public float GetChargeRate()
            {
                return _getChargeRate?.Invoke(_block) ?? -1;
            }

            public float HpToChargeRatio()
            {
                return _hpToChargeRatio?.Invoke(_block) ?? -1;
            }

            public float GetMaxCharge()
            {
                return _getMaxCharge?.Invoke(_block) ?? -1;
            }

            public float GetCharge()
            {
                return _getCharge?.Invoke(_block) ?? -1;
            }

            public float GetPowerUsed()
            {
                return _getPowerUsed?.Invoke(_block) ?? -1;
            }

            public float GetPowerCap()
            {
                return _getPowerCap?.Invoke(_block) ?? -1;
            }

            public float GetMaxHpCap()
            {
                return _getMaxHpCap?.Invoke(_block) ?? -1;
            }

            public bool IsShieldUp()
            {
                return _isShieldUp?.Invoke(_block) ?? false;
            }

            public string ShieldStatus()
            {
                return _shieldStatus?.Invoke(_block) ?? string.Empty;
            }

            public bool EntityBypass(IMyEntity entity, bool remove = false)
            {
                return _entityBypass?.Invoke(_block, entity, remove) ?? false;
            }

            public bool EntityBypassPb(long entity, bool remove = false)
            {
                return _entityBypassPb?.Invoke(_block, entity, remove) ?? false;
            }

            public bool GridHasShield(IMyCubeGrid grid)
            {
                return _gridHasShield?.Invoke(grid) ?? false;
            }

            public bool GridShieldOnline(IMyCubeGrid grid)
            {
                return _gridShieldOnline?.Invoke(grid) ?? false;
            }

            public bool ProtectedByShield(IMyEntity entity)
            {
                return _protectedByShield?.Invoke(entity) ?? false;
            }

            public IMyTerminalBlock GetShieldBlock(IMyEntity entity)
            {
                return _getShieldBlock?.Invoke(entity) ?? null;
            }

            public bool IsShieldBlock()
            {
                return _isShieldBlock?.Invoke(_block) ?? false;
            }

            public IMyTerminalBlock GetClosestShield(Vector3D pos)
            {
                return _getClosestShield?.Invoke(pos) ?? null;
            }

            public double GetDistanceToShield(Vector3D pos)
            {
                return _getDistanceToShield?.Invoke(_block, pos) ?? -1;
            }

            public Vector3D? GetClosestShieldPoint(Vector3D pos)
            {
                return _getClosestShieldPoint?.Invoke(_block, pos) ?? null;
            }
        }
    }
}