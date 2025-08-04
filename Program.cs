using Sandbox.Game.EntityComponents;
using Sandbox.ModAPI.Ingame;
using Sandbox.ModAPI.Interfaces;
using SpaceEngineers.Game.ModAPI.Ingame;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using VRage;
using VRage.Collections;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.GUI.TextPanel;
using VRage.Game.ModAPI.Ingame;
using VRage.Game.ModAPI.Ingame.Utilities;
using VRage.Game.ObjectBuilders.Definitions;
using VRageMath;

namespace IngameScript
{
    public partial class Program : MyGridProgram
    {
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
        StringBuilder perfData = new StringBuilder("No performance Information available!");
        List<string> perfKnownKeys = new List<string>(); // All known method names
        Dictionary<string, int> perfMethods = new Dictionary<string, int>(); // Updated every frame
        List<int> perfInstructions = new List<int>(new int[100]);
        List<double> perfRuntimes = new List<double>(new double[100]);
        double maxInstructions, maxRuntime;
        int perfIndex = 0;
        DateTime perfStartTime;

        string[] perfSteps =
        {
            "Travel", "Lead", "Shoot", "FollowThrough", "TargetSelection", "WeaponManagement",
            "Communications", "Navigation", "ThrustControl", "GyroControl"
        };

        // Display Manager
        DisplayManager display;

        List<PID> Controllers1D;
        List<PI3D> Controllers3D;
        IMyRemoteControl RemoteControl;
        MyGyroDriver GyroDriver;
        MyThrustDriver ThrustDriver;
        DroneCommsObject Comms;
        MySelector Selector;
        MyIni Ini = new MyIni();
        StateRing Navigation = new StateRing();
        ThirdsTimer StateTimer;
        WcPbApi MyWcApi;
        ShPbApi MyShApi;
        List<IMyTerminalBlock> MainWeapons = new List<IMyTerminalBlock>();
        List<IMyTerminalBlock> MissWeapons = new List<IMyTerminalBlock>();
        List<IMyTerminalBlock> TempTermBlocks = new List<IMyTerminalBlock>();
        List<MyDetectedEntityInfo> Threats, Obstacles;
        MyDetectedEntityInfo Target, Target2, Obstacle;
        Dictionary<string, int> MainWepMap;
        Vector3D Waypoint = Vector3D.Zero; // Changed from Center to Waypoint
        bool HasWaypoint = false; // Track if waypoint is set
        double EngageRange;
        double LoiterRange;
        double WaypointRange = 100; // Distance to consider waypoint "reached"
        double MinFriendlyRange = 1000;
        double Speed = 80;
        double Tolerance = .01;
        double JerkComp;
        double MissileTolerance;
        int TravelTime;
        int LeadTime;
        int ShootTime;
        int FollowThroughTime;
        int EvadeTime;
        long Counter = 0;
        string Channel;
        long PriorityTarget;
        bool RunPerm, Run, ShootOn, ShootNScoot;
        float Countdown;
        int Count = 0;
        bool Startup = true;
        bool HasMissiles = false;
        ulong TotalTime = 0;
        string RedirectTag = "TargetRedirect";
        bool AllowRedirect = true;
        IMyBroadcastListener RedirectListener;
        double shootAngle = -1;
        double shootDisplacement = -1;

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
            Controllers1D = new List<PID>()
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
            Controllers3D = new List<PI3D>()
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
            string gpsString = Ini.Get("Settings", "Waypoint").ToString();
            if (!string.IsNullOrEmpty(gpsString))
            {
                ParseGPS(gpsString);
            }
            else
            {
                HasWaypoint = false;
            }

            WaypointRange = Ini.Get("Settings", "WaypointRange").ToDouble();
            Speed = Ini.Get("Settings", "Speed").ToDouble();
            JerkComp = Ini.Get("Settings", "JerkComp").ToDouble();
            MissileTolerance = Ini.Get("Settings", "MissileTolerance").ToDouble();
            double kExposure = Ini.Get("Priority", "kExposure").ToDouble();
            double kSize = Ini.Get("Priority", "kSize").ToDouble();
            double kThreat = Ini.Get("Priority", "kThreat").ToDouble();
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
                string[] parts = gpsString.Split(':');
                if (parts.Length >= 5)
                {
                    double x = double.Parse(parts[2]);
                    double y = double.Parse(parts[3]);
                    double z = double.Parse(parts[4]);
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
            Action TravelOSR = delegate() { StateTimer = new ThirdsTimer(TravelTime * 60); };
            Action TravelOSF = delegate() { StateTimer.Reset(); };
            Action LeadOSR = delegate() { StateTimer = new ThirdsTimer(LeadTime * 60); };
            Action LeadOSF = delegate() { StateTimer.Reset(); };
            Action ShootOSR = delegate()
            {
                StateTimer = new ThirdsTimer(ShootTime * 60);
                ShootOn = true;
            };
            Action ShootOSF = delegate()
            {
                StateTimer.Reset();
                ShootOn = false;
            };
            Action FollowThroughOSR = delegate() { StateTimer = new ThirdsTimer(FollowThroughTime * 60); };
            Action FollowThroughOSF = delegate() { StateTimer.Reset(); };

            Navigation.Add("Travel", TravelOSR, Travel, TravelOSF);
            Navigation.Add("Lead", LeadOSR, Lead, LeadOSF);
            Navigation.Add("Shoot", ShootOSR, Shoot, ShootOSF);
            Navigation.Add("FollowThrough", FollowThroughOSR, FollowThrough, FollowThroughOSF);
            // Removed Evade - now cycles: Travel -> Lead -> Shoot -> FollowThrough -> Travel
            Navigation.Start();
        }

        // Performance monitoring methods
        void StartPerformanceTimer(bool reset = false)
        {
            if (reset)
            {
                perfStartTime = DateTime.Now;
                return;
            }
        }

        void UpdatePerformanceData(string methodName)
        {
            int instructions = Runtime.CurrentInstructionCount;
            double runtime = (DateTime.Now - perfStartTime).TotalMilliseconds;

            if (!perfMethods.ContainsKey(methodName))
            {
                perfMethods[methodName] = 0;
                perfKnownKeys.Add(methodName);
            }

            perfMethods[methodName] = instructions;

            // Only update frame-level stats when completing a full cycle (Count == 7)
            if (Count == 7)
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

        string FormatPerfData()
        {
            StringBuilder sb = new StringBuilder();

            sb.AppendLine($"Instructions: {Runtime.CurrentInstructionCount} / {Runtime.MaxInstructionCount}");
            sb.AppendLine($"Max. Instructions: {maxInstructions} / {Runtime.MaxInstructionCount}");
            sb.AppendLine($"Avg. Instructions: {Math.Floor(perfInstructions.Average())} / {Runtime.MaxInstructionCount}");
            sb.AppendLine();
            sb.AppendLine($"Last runtime: {Runtime.LastRunTimeMs:N2} ms");
            sb.AppendLine($"Max. runtime: {maxRuntime:N4} ms");
            sb.AppendLine($"Avg. runtime: {perfRuntimes.Average():N3} ms");
            sb.AppendLine();
            sb.AppendLine("Instructions per Method:");

            foreach (var name in perfKnownKeys)
            {
                int val = perfMethods.ContainsKey(name) ? perfMethods[name] : 0;
                sb.AppendLine($"- {name}: {val}");
            }

            return sb.ToString();
        }

        public void Main(string argument, UpdateType updateSource)
        {
            StartPerformanceTimer(true);
            display.Clear(); // Clear previous frame data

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

                switch (Count)
                {
                    case 0:
                        StartPerformanceTimer();
                        Navigation.Run();
                        UpdatePerformanceData("Navigation");
                        break;

                    case 1:
                        StartPerformanceTimer();
                        ThrustDriver.Run();
                        UpdatePerformanceData("ThrustControl");
                        break;

                    case 2:
                        StartPerformanceTimer();
                        GyroDriver.Run();
                        UpdatePerformanceData("GyroControl");
                        break;

                    case 3:
                        StartPerformanceTimer();
                        Target = PickTarget();
                        UpdatePerformanceData("TargetSelection");
                        break;

                    case 4:
                        StartPerformanceTimer();
                        AssignTarget();
                        ShootMissiles();
                        UpdatePerformanceData("WeaponManagement");
                        break;

                    case 5:
                        StartPerformanceTimer();
                        CheckMessages();
                        UpdatePerformanceData("Communications");
                        break;

                    case 6:
                        // Maybe reserve for diagnostics or extra logic
                        break;

                    case 7:
                        // Complete the performance cycle and update display
                        UpdatePerformanceData("FrameComplete");
                        UpdateDisplayData();
                        display.UpdateDisplay();
                        break;
                }

                Count++;
                if (Count > 7) Count = 0;

                // Only echo display when we have complete frame data (every 8th tick)
                if (Count == 0)
                {
                    Echo(display.GetDisplayContent());
                }
            }
            else
            {
                // Standby mode
                UpdateStandbyDisplay();
                display.UpdateDisplay();
                Echo(display.GetDisplayContent());

                string message = Comms.RecieveMessages();
                Comms.ClearMessages();
                display.AddStatusInfo("Message: " + message);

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
                {
                    Countdown -= 1.0f / 60.0f;
                }
                else if (RunPerm && Countdown <= 0 && !Run)
                {
                    Run = true;
                }
            }
        }

        void UpdateDisplayData()
        {
            // Core status information
            MyDetectedEntityInfo currentWcFocus = MyWcApi._getAiFocus(Me.CubeGrid.EntityId, 0);
            string targetName = currentWcFocus.EntityId != 0 ? currentWcFocus.Name : Target.Name ?? "None";
            display.SetTargetInfo(targetName);
            display.SetCurrentMode(Navigation.Name() + " " + StateTimer.Acc);
            display.SetShieldInfo(MyShApi.GetShieldPercent().ToString("P0"));

            // Waypoint information
            if (HasWaypoint)
            {
                double distToWaypoint = (Waypoint - Me.CubeGrid.GetPosition()).Length();
                display.SetWaypointDistance(distToWaypoint);
            }

            // Shooting data
            display.SetShootingData(shootAngle, shootDisplacement);

            // Performance data - use the stable perfData StringBuilder
            display.SetPerformanceData(perfData.ToString());
        }

        void UpdateStandbyDisplay()
        {
            display.AddStatusInfo("Drone standing by.");
            display.AddStatusInfo("Run Permission: " + RunPerm.ToString());
            display.AddStatusInfo("Launch in: " + Countdown.ToString("0.0") + " seconds");
        }

        public void Travel()
        {
            LocateObjectives();

            Vector3D vForward = ThrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            Vector3D vNmeRange = Target.Position - Me.CubeGrid.GetPosition();
            Vector3D vFndrange = Obstacle.Position - Me.CubeGrid.GetPosition();

            // Use CONSISTENT range target - don't switch between Loiter and Engage
            double targetRange = EngageRange; // Or LoiterRange - pick ONE and stick with it

            // Simplified range control - primary goal
            Controllers1D[3].Load(targetRange, vNmeRange.Length());
            double rangeError = Controllers1D[3].Run();

            // Friendly avoidance - secondary goal
            Controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + MinFriendlyRange));
            double avoidanceForce = Controllers1D[4].Run();

            // Keep the original movement structure but with better balance
            var moveDirection = Vector3D.Zero;

            // Calculate all the forces like the original, but with better tuning
            double eForward = Math.Max(0, (Speed - vForward.Length()) * 0.2); // Gentler forward thrust
            double eNmeRange = rangeError * 1.0; // Reduced range control aggressiveness  
            double eFndrange = avoidanceForce;
            double eEvade = 0.5; // Much reduced orbital movement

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
                    Vector3D vEvade = Vector3D.Normalize(Vector3D.Cross(vForward, vNmeRange));
                    moveDirection += vEvade * eEvade;
                }

                moveDirection = Vector3D.Normalize(moveDirection);
            }
            else
            {
                moveDirection = ThrustDriver.ForwardBlock.WorldMatrix.Forward;
            }

            // Normalize and apply speed limit
            if (!moveDirection.IsZero())
            {
                moveDirection = Vector3D.Normalize(moveDirection);
            }

            // Reduced speed for better control
            var motionVector = moveDirection * (Speed * 0.7); // Reduced from full speed
            ThrustDriver.Load(motionVector);

            // Simplified orientation control
            Controllers1D[5].Load(0, (double)ThrustDriver.Error.Length());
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

        Vector3D TargetPos = Vector3D.Zero;
        Vector3D TargetVel = Vector3D.Zero;
        Vector3D TargetAcc = Vector3D.Zero;
        Vector3D TargetJrk = Vector3D.Zero;
        Vector3D LastPos = Vector3D.Zero;
        Vector3D LastVel = Vector3D.Zero;
        Vector3D LastAcc = Vector3D.Zero;
        Vector3D LastJrk = Vector3D.Zero;
        Vector3D LeadPoint = Vector3D.Zero;

        ulong LastTime = 0;

        //double jrkLpf = 0;
        Vector3D jerkLpfVector = Vector3D.Zero;
        Queue<double> Lpf = new Queue<double>();

        public void Lead()
        {
            LocateObjectives();

            if (MainWeapons.Count == 0 || !MainWeapons.First().IsFunctional || Target.IsEmpty())
            {
                Travel();
                return;
            }

            double currentRange = (Target.Position - Me.CubeGrid.GetPosition()).Length();

            // Targeting calculations with proper null checks
            int timeDelta = (int)(TotalTime - LastTime);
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
                {
                    predictedPos = MyWcApi.GetPredictedTargetPosition(MainWeapons.First(), Target.EntityId,
                        MainWepMap.First().Value);
                }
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
            TargetVel = (TargetPos - LastPos);
            LastAcc = TargetAcc;
            TargetAcc = (TargetVel - LastVel);
            LastJrk = TargetJrk;
            TargetJrk = (TargetAcc - LastAcc);

            Lpf.Enqueue(TargetJrk.Length());
            if (Lpf.Count() > 15)
                Lpf.Dequeue();
            jerkLpfVector = Vector3D.Zero;
            foreach (var x in Lpf)
                jerkLpfVector += x;
            if (Lpf.Count() > 0)
                jerkLpfVector = jerkLpfVector / Lpf.Count();

            // CONSISTENT movement - use same logic as Travel() but with EngageRange
            Vector3D vForward = ThrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            Vector3D vNmeRange = Target.Position - Me.CubeGrid.GetPosition();
            Vector3D vFndrange = Obstacle.Position - Me.CubeGrid.GetPosition();

            // Same range control as Travel() - NO SWITCHING
            Controllers1D[3].Load(EngageRange, vNmeRange.Length());
            double rangeError = Controllers1D[3].Run();

            Controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + MinFriendlyRange));
            double avoidanceForce = Controllers1D[4].Run();

            // Use the same balanced movement as Travel()
            Vector3D vEvade = Vector3D.Normalize(Vector3D.Cross(vForward, vNmeRange));

            var moveDirection = Vector3D.Zero;

            double eForward = 3; // Reduced forward during aiming
            double eNmeRange = rangeError * 0.8; // Slightly reduced range control during aiming
            double eFndrange = avoidanceForce;
            double eEvade = 0.3; // Gentle orbital during aiming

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

            if (!moveDirection.IsZero())
            {
                moveDirection = Vector3D.Normalize(moveDirection);
            }

            // Reduced speed for better control
            var motionVector = (moveDirection * Speed * 0.7); // Reduced from full speed
            ThrustDriver.Load(motionVector);

            // Aiming logic (keep existing)
            LeadPoint = Me.CubeGrid.GetPosition() - TargetPos;
            if (JerkComp != 0)
                LeadPoint += Math.Pow(vNmeRange.Length() * JerkComp, 3) * (1 / 6) * jerkLpfVector;

            var tangent = Vector3D.Normalize(LeadPoint);
            var normal = Vector3D.Zero;
            GyroDriver.Load(tangent, normal);

            // Add safety check for weapon ready state
            bool weaponReady = false;
            try
            {
                if (MainWeapons.First() != null && MainWeapons.First().IsFunctional)
                {
                    weaponReady = MyWcApi.IsWeaponReadyToFire(MainWeapons.First());
                }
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

            bool found = LocateObjectives();
            Vector3D targetVec = LeadPoint;
            targetVec = Vector3D.Normalize(targetVec);
            Vector3D aimVector = ThrustDriver.ForwardBlock.WorldMatrix.Forward;
            double angle = Math.Abs(Math.Acos(Vector3D.Dot(targetVec, aimVector)) - MathHelper.Pi);
            double displ = angle * (Target.Position - Me.WorldMatrix.Translation).Length();
            shootAngle = MathHelper.ToDegrees(angle);
            shootDisplacement = displ;
            try
            {
                //if (MyWcApi.IsTargetAligned(MainWeapons.First(), Target.EntityId, MainWepMap.First().Value) && ShootOn && displ < Tolerance && jrkLpf < 10)
                if (ShootOn && displ < Tolerance && jerkLpfVector.Length() < 4)
                    foreach (var weapon in MainWeapons)
                        if (weapon.IsFunctional)
                            MyWcApi.FireWeaponOnce(weapon);
            }
            catch (Exception e)
            {
                display.AddDebugInfo("Target not found");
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
            long lastId = Target.EntityId;
            MyDetectedEntityInfo defaultEnt = new MyDetectedEntityInfo();

            // FIRST: Check if WeaponCore has an AI focus - this is GOD
            MyDetectedEntityInfo wcFocus = MyWcApi._getAiFocus(Me.CubeGrid.EntityId, 0);
            if (wcFocus.EntityId != 0)
            {
                display.AddDebugInfo($"Using WC AI Focus: {wcFocus.Name} (ID: {wcFocus.EntityId})");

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
                    else
                        return Obstacles.First();
                }

                temp?.Clear();
                temp = new Dictionary<MyDetectedEntityInfo, float>();
                MyWcApi.GetSortedThreats(MainWeapons.First(), temp);

                // Look for the priority target in the threats list
                foreach (var target in temp)
                {
                    if (target.Key.EntityId == PriorityTarget)
                    {
                        display.AddDebugInfo($"Using Priority Target: {target.Key.Name} (ID: {target.Key.EntityId})");

                        if (target.Key.EntityId != lastId)
                            foreach (var controller in Controllers1D)
                                controller.Reset();

                        return target.Key;
                    }
                }
            }

            // THIRD: Fall back to automatic selection only if no WC focus and no priority
            display.AddDebugInfo("No WC AI Focus or Priority Target - using automatic selection");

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
                Vector3D dist = obstacle.Position - Me.CubeGrid.GetPosition();
                if (dist.Length() < closestObstacle)
                {
                    closestObstacle = dist.Length();
                    Obstacle = obstacle;
                }
            }

            MyDetectedEntityInfo newTarget = Selector.SelectTarget();

            if (newTarget.EntityId != lastId)
                foreach (var controller in Controllers1D)
                    controller.Reset();

            display.AddDebugInfo($"Auto-selected target: {newTarget.Name} (ID: {newTarget.EntityId})");
            return newTarget;
        }

        Dictionary<MyDetectedEntityInfo, float> temp;

        public bool LocateObjectives()
        {
            bool found = false;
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
            for (int i = MainWeapons.Count - 1; i >= 0; i--)
            {
                if (!MainWeapons[i].IsFunctional)
                    MainWeapons.RemoveAt(i);
            }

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
                string messageType = message.Split(':')[0];
                if (messageType.ToLower() == "Priority".ToLower())
                {
                    string name = message.Split(':')[1];
                    if (name == "0")
                        PriorityTarget = 0;
                    foreach (var target in Threats)
                        if (target.Name.Contains(name))
                            PriorityTarget = target.EntityId;
                }
                else if (messageType.ToLower() == "Loiter".ToLower())
                {
                    string name = message.Split(':')[1];
                    double a = 0;
                    double.TryParse(name, out a);
                    if (a != 0)
                        LoiterRange = a;
                }
                else if (messageType.ToLower() == "Range".ToLower())
                {
                    string name = message.Split(':')[1];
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
                MyIGCMessage redirectMsg = RedirectListener.AcceptMessage();
                if (redirectMsg.Tag == RedirectTag && AllowRedirect)
                {
                    long targetId = (long)redirectMsg.Data;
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
            List<MyDefinitionId> tempWeapons = new List<MyDefinitionId>();
            MainWepMap = new Dictionary<string, int>(); // Initialize here
            MyWcApi.GetAllCoreTurrets(tempWeapons);
            List<string> definitionSubIds = new List<string>();
            tempWeapons.ForEach(d => definitionSubIds.Add(d.SubtypeName));

            //GetMain fixed launchers
            MainWeapons.Clear(); // Clear before adding
            var mainGroup = GridTerminalSystem.GetBlockGroupWithName("Main");
            if (mainGroup != null)
            {
                mainGroup.GetBlocks(MainWeapons);
            }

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
            {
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

        public enum Mode
        {
            Lead,
            Shoot,
            Hold,
            Evade,
            Travel
        }

        // Display Manager Class
        public class DisplayManager
        {
            private StringBuilder displayContent;
            private List<string> statusInfo;
            private List<string> debugInfo;
            private string targetInfo;
            private string currentMode;
            private string shieldInfo;
            private double waypointDistance;
            private bool hasWaypointDistance;
            private double shootAngle;
            private double shootDisplacement;
            private string performanceData;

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
                if (hasWaypointDistance)
                {
                    displayContent.AppendLine($"Waypoint Distance: {waypointDistance:N0}m");
                }

                // Shooting data
                displayContent.AppendLine($"Angle: {shootAngle:N3}");
                displayContent.AppendLine($"Displacement: {shootDisplacement:N3}");

                // Additional status information
                foreach (var info in statusInfo)
                {
                    displayContent.AppendLine(info);
                }

                // Debug information (only show a few recent ones to avoid spam)
                if (debugInfo.Count > 0)
                {
                    displayContent.AppendLine("\n=== DEBUG ===");
                    int debugCount = Math.Min(3, debugInfo.Count);
                    for (int i = debugInfo.Count - debugCount; i < debugInfo.Count; i++)
                    {
                        displayContent.AppendLine(debugInfo[i]);
                    }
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
            public double KExposure { get; private set; }
            public double KSize { get; private set; }
            public double KThreat { get; private set; }
            Vector3D CoT = Vector3D.Zero;
            Vector3D ReferencePoint = Vector3D.Zero; // Changed from Center to ReferencePoint

            List<MyTuple<double, double, double, double, MyDetectedEntityInfo>> vals =
                new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();

            MyGridProgram Program;

            public MySelector(double kExposure, double kSize, double kThreat, Vector3D referencePoint,
                MyGridProgram program)
            {
                KExposure = kExposure;
                KSize = kSize;
                KThreat = kThreat;
                ReferencePoint = referencePoint;
                Program = program;
            }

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
                double a = input - inputMin;
                double b = inputMax - inputMin;
                double c = a / b;
                return c;
            }

            public void GetValues(Dictionary<MyDetectedEntityInfo, float> targetList)
            {
                double exposure, size, threat, cd;
                vals?.Clear();
                vals = new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();
                foreach (var target in targetList)
                {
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
            }

            public MyDetectedEntityInfo SelectTarget()
            {
                double maxexposure = 0, maxsize = 0, maxthreat = 0, maxcd = 0;
                double minexposure = 0, minsize = 0, minthreat = 0, mincd = 0;
                bool first = true;
                foreach (var target in vals)
                {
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
                }

                double bestValue = -1;
                MyDetectedEntityInfo bestTarget = new MyDetectedEntityInfo();
                foreach (var target in vals)
                {
                    double value =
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
            public int Acc { get; private set; }
            public int Pre { get; private set; }
            public bool TT { get; private set; }
            public bool Dn { get; private set; }
            public bool En { get; private set; }

            public ThirdsTimer(int preset)
            {
                Acc = 0;
                Pre = preset;
            }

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
            public int State { get; private set; }
            public Dictionary<int, string> ActionNames { get; private set; }
            Dictionary<int, MyTuple<Action, Action, Action>> Actions;
            int total = 0;

            public StateRing()
            {
                ActionNames = new Dictionary<int, string>();
                Actions = new Dictionary<int, MyTuple<Action, Action, Action>>();
                State = 0;
            }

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
            IMyIntergridCommunicationSystem _IGC;
            string _broadcastTag = "";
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
                    MyIGCMessage myIGCMessage = _myBroadcastListener.AcceptMessage();
                    if (myIGCMessage.Tag == _broadcastTag)
                    {
                        // This is our tag
                        if (myIGCMessage.Data is string)
                        {
                            if (myIGCMessage.Data.ToString() != "")
                            {
                                Messages.Add(myIGCMessage.Data.ToString());
                            }
                        }
                    }
                }

                if (Messages.Count > 0)
                {
                    return Messages.First();
                }
                else
                {
                    return "";
                }
            }

            public void SendMessage(string _message)
            {
                //from Malware / Wicorel: IGC-Example-1-Simple-Echo-Example
                if (_message != "")
                {
                    _IGC.SendBroadcastMessage(_broadcastTag, _message);
                }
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
                var VelocityPv = ForwardBlock.GetShipVelocities().LinearVelocity;
                Error = VelocityPv - sp;
                Thrust.Load(Vector3D.Zero, Error);
            }

            internal void Run()
            {
                Vector3D thrustVector = Thrust.Run();
                foreach (var thruster in Thrusters)
                {
                    double thrusterDot = Vector3D.Dot(thruster.WorldMatrix.Backward, thrustVector);
                    if (thrusterDot > 0)
                    {
                        thruster.ThrustOverridePercentage = (float)thrusterDot;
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
                /*Whip's ApplyGyroOverride - Last modified: 2020/08/27
                            Takes pitch, yaw, and roll speeds relative to the gyro's backwards
                            ass rotation axes.
                            Modified by Velcro*/ // X : Pitch, Y : Yaw, Z : Roll
                rotationVec.X = -rotationVec.X;
                var _rotationVec = rotationVec; //because keen does some weird stuff with signs
                var relativeRotationVec = Vector3D.TransformNormal(_rotationVec, ForwardBlock.WorldMatrix);
                foreach (var thisGyro in Gyros)
                {
                    var transformedRotationVec =
                        Vector3D.TransformNormal(relativeRotationVec, Matrix.Transpose(thisGyro.WorldMatrix));
                    thisGyro.Pitch = (float)transformedRotationVec.X;
                    thisGyro.Yaw = (float)transformedRotationVec.Y;
                    thisGyro.Roll = (float)transformedRotationVec.Z;
                    thisGyro.GyroOverride = true;
                }
            }

            internal void Load(Vector3D tangentVector, Vector3D nearNormalVector)
            {
                Vector3D biTangentVector = Vector3D.Cross(tangentVector, nearNormalVector);
                var _normalVector = Vector3D.Cross(tangentVector, biTangentVector);
                Vector3D transformedTangent =
                    Vector3D.TransformNormal(tangentVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));
                Vector3D transformedNormal =
                    Vector3D.TransformNormal(_normalVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));

                /*double pitchError = Math.Asin(transformedTangent.Y);
                    double yawError =  Math.Asin(transformedTangent.X);
                    double rollError = Math.Asin(transformedNormal.X) * 0;*/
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
                ApplyGyroOverride(gyroRpms);
            }
        }

        public class PID
        {
            public double Kp { get; private set; } = 0;
            public double Ki { get; private set; } = 0;
            public double Ki2 { get; private set; } = 0;
            public double Kd { get; private set; } = 0;
            public double PosClamp { get; private set; } = 0;
            public double NegClamp { get; private set; } = 0;
            public double Cv { get; private set; } = 0;
            private double error, last, acc, ac2;
            MyGridProgram Program;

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
                else if (Cv + (acc + error) * Ki < NegClamp && Ki != 0)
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
            public double Kp { get; private set; }
            public double Ki { get; private set; }
            public double Kd { get; private set; }
            public double Clamp { get; private set; }
            public Vector3D Cv { get; private set; }
            private Vector3D error, last, acc;
            MyGridProgram Program;

            public PI3D(MyIni ini, string name, MyGridProgram program)
            {
                Kp = ini.Get(name, "Kp").ToDouble();
                Ki = ini.Get(name, "Ki").ToDouble();
                Kd = ini.Get(name, "Kd").ToDouble();
                Clamp = ini.Get(name, "Clamp").ToDouble();
                Program = program;
            }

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
            public Func<long, int, MyDetectedEntityInfo> _getAiFocus;
            private Action<ICollection<MyDefinitionId>> _getCoreWeapons;
            private Action<ICollection<MyDefinitionId>> _getCoreStaticLaunchers;
            private Action<ICollection<MyDefinitionId>> _getCoreTurrets;
            private Func<Sandbox.ModAPI.Ingame.IMyTerminalBlock, IDictionary<string, int>, bool> _getBlockWeaponMap;

            private Action<Sandbox.ModAPI.Ingame.IMyTerminalBlock, IDictionary<MyDetectedEntityInfo, float>>
                _getSortedThreats;

            private Func<Sandbox.ModAPI.Ingame.IMyTerminalBlock, long, int, bool> _setAiFocus;
            private Action<Sandbox.ModAPI.Ingame.IMyTerminalBlock, long, int> _setWeaponTarget;
            private Action<Sandbox.ModAPI.Ingame.IMyTerminalBlock, bool, int> _fireWeaponOnce;
            private Action<Sandbox.ModAPI.Ingame.IMyTerminalBlock, bool, bool, int> _toggleWeaponFire;
            private Func<Sandbox.ModAPI.Ingame.IMyTerminalBlock, int, bool, bool, bool> _isWeaponReadyToFire;
            private Func<Sandbox.ModAPI.Ingame.IMyTerminalBlock, long, int, bool> _canShootTarget;
            private Func<Sandbox.ModAPI.Ingame.IMyTerminalBlock, long, int, Vector3D?> _getPredictedTargetPos;

            public bool Activate(Sandbox.ModAPI.Ingame.IMyTerminalBlock pbBlock)
            {
                var dict = pbBlock.GetProperty("WcPbAPI")?.As<IReadOnlyDictionary<string, Delegate>>()
                    .GetValue(pbBlock);
                if (dict == null) throw new Exception("WcPbAPI failed to activate");
                return ApiAssign(dict);
            }

            public bool ApiAssign(IReadOnlyDictionary<string, Delegate> delegates)
            {
                if (delegates == null)
                    return false;

                AssignMethod(delegates, "GetAiFocus", ref _getAiFocus);
                AssignMethod(delegates, "GetCoreWeapons", ref _getCoreWeapons);
                AssignMethod(delegates, "GetCoreStaticLaunchers", ref _getCoreStaticLaunchers);
                AssignMethod(delegates, "GetCoreTurrets", ref _getCoreTurrets);
                AssignMethod(delegates, "GetBlockWeaponMap", ref _getBlockWeaponMap);
                AssignMethod(delegates, "GetSortedThreats", ref _getSortedThreats);
                AssignMethod(delegates, "SetAiFocus", ref _setAiFocus);
                AssignMethod(delegates, "SetWeaponTarget", ref _setWeaponTarget);
                AssignMethod(delegates, "FireWeaponOnce", ref _fireWeaponOnce);
                AssignMethod(delegates, "ToggleWeaponFire", ref _toggleWeaponFire);
                AssignMethod(delegates, "IsWeaponReadyToFire", ref _isWeaponReadyToFire);
                AssignMethod(delegates, "CanShootTarget", ref _canShootTarget);
                AssignMethod(delegates, "GetPredictedTargetPosition", ref _getPredictedTargetPos);
                return true;
            }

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

            public void GetAllCoreWeapons(ICollection<MyDefinitionId> collection) =>
                _getCoreWeapons?.Invoke(collection);

            public void GetAllCoreStaticLaunchers(ICollection<MyDefinitionId> collection) =>
                _getCoreStaticLaunchers?.Invoke(collection);

            public void GetAllCoreTurrets(ICollection<MyDefinitionId> collection) =>
                _getCoreTurrets?.Invoke(collection);

            public bool GetBlockWeaponMap(Sandbox.ModAPI.Ingame.IMyTerminalBlock weaponBlock,
                IDictionary<string, int> collection) =>
                _getBlockWeaponMap?.Invoke(weaponBlock, collection) ?? false;

            public void GetSortedThreats(Sandbox.ModAPI.Ingame.IMyTerminalBlock pBlock,
                IDictionary<MyDetectedEntityInfo, float> collection) =>
                _getSortedThreats?.Invoke(pBlock, collection);

            public bool SetAiFocus(Sandbox.ModAPI.Ingame.IMyTerminalBlock pBlock, long target, int priority = 0) =>
                _setAiFocus?.Invoke(pBlock, target, priority) ?? false;

            public void SetWeaponTarget(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, long target, int weaponId = 0) =>
                _setWeaponTarget?.Invoke(weapon, target, weaponId);

            public void FireWeaponOnce(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, bool allWeapons = true,
                int weaponId = 0) =>
                _fireWeaponOnce?.Invoke(weapon, allWeapons, weaponId);

            public void ToggleWeaponFire(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, bool on, bool allWeapons,
                int weaponId = 0) =>
                _toggleWeaponFire?.Invoke(weapon, on, allWeapons, weaponId);

            public bool IsWeaponReadyToFire(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, int weaponId = 0,
                bool anyWeaponReady = true,
                bool shootReady = false) =>
                _isWeaponReadyToFire?.Invoke(weapon, weaponId, anyWeaponReady, shootReady) ?? false;

            public bool CanShootTarget(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, long targetEnt, int weaponId) =>
                _canShootTarget?.Invoke(weapon, targetEnt, weaponId) ?? false;

            public Vector3D? GetPredictedTargetPosition(Sandbox.ModAPI.Ingame.IMyTerminalBlock weapon, long targetEnt,
                int weaponId) =>
                _getPredictedTargetPos?.Invoke(weapon, targetEnt, weaponId) ?? null;
        }

        internal class ShPbApi
        {
            private IMyTerminalBlock _block;
            private IMyTerminalBlock _shieldBlock;

            public void SetActiveShield(IMyTerminalBlock block) => _shieldBlock = block;

            public ShPbApi(IMyTerminalBlock block)
            {
                _block = block;
                // Simple constructor - no API initialization needed
            }

            public float GetShieldPercent()
            {
                // Return -1 to indicate no shields available
                // This makes the script work without shields
                return -1;
            }

            public IMyTerminalBlock GetShieldBlock(IMyEntity entity) => null;

            public bool IsShieldBlock() => false;
        }
    }
}