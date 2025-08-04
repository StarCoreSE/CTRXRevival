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
            Idle, // New state for when no target/waypoint
            Travel, // Moving to waypoint or maintaining range
            Lead, // Acquiring target lock
            Shoot, // Actively shooting
            FollowThrough, // Post-shoot tracking
            Evade // Future implementation
        }

        private bool _allowRedirect = true;
        private string _channel;
        private DroneCommsObject _comms;

        private List<Pid> _controllers1D;
        private List<Pi3D> _controllers3D;
        private int _count;
        private float _countdown;

        // Display Manager
        private readonly DisplayManager _display;
        private double _engageRange;
        private int _followThroughTime;
        private MyGyroDriver _gyroDriver;
        private bool _hasMissiles;
        private bool _hasWaypoint; // Track if waypoint is set
        private readonly MyIni _ini = new MyIni();
        private double _jerkComp;

        //double jrkLpf = 0;
        private Vector3D _jerkLpfVector = Vector3D.Zero;
        private Vector3D _lastAcc = Vector3D.Zero;
        private Vector3D _lastPos = Vector3D.Zero;

        private readonly ulong _lastTime = 0;
        private Vector3D _lastVel = Vector3D.Zero;
        private Vector3D _leadPoint = Vector3D.Zero;
        private int _leadTime;
        private readonly Queue<double> _lpf = new Queue<double>();
        private readonly List<IMyTerminalBlock> _mainWeapons = new List<IMyTerminalBlock>();
        private Dictionary<string, int> _mainWepMap;
        private double _maxInstructions;
        private double _minFriendlyRange = 1000;
        private double _missileTolerance;
        private readonly List<IMyTerminalBlock> _missWeapons = new List<IMyTerminalBlock>();
        private readonly ShPbApi _myShApi;
        private readonly WcPbApi _myWcApi;

        // State machine instead of state ring
        private Mode _currentMode = Mode.Idle;
        private ThirdsTimer _stateTimer;

        private readonly Profiler _profiler;

        private int _wcTargetUpdateTimer = 0;
        private const int WC_UPDATE_INTERVAL = 10; // Update WC targets every 10 ticks

        private IMyGyro _masterGyro; // Single gyro for control
        private int _igcCheckTimer = 0;
        private const int IGC_CHECK_INTERVAL = 10; // Check IGC every 10 ticks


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
        private readonly List<int> _perfInstructions = new List<int>(new int[100]);
        private readonly List<string> _perfKnownKeys = new List<string>(); // All known method names
        private readonly Dictionary<string, int> _perfMethods = new Dictionary<string, int>(); // Updated every frame

        private long _priorityTarget;
        private IMyBroadcastListener _redirectListener;
        private string _redirectTag = "TargetRedirect";
        private IMyRemoteControl _remoteControl;
        private bool _runPerm, _run, _shootOn, _shootNScoot;
        private MySelector _selector;
        private double _shootAngle = -1;
        private double _shootDisplacement = -1;
        private int _shootTime;
        private double _speed = 80;
        private bool _startup = true;
        private MyDetectedEntityInfo _target, _obstacle;
        private Vector3D _targetAcc = Vector3D.Zero;
        private Vector3D _targetJrk = Vector3D.Zero;

        private Vector3D _targetPos = Vector3D.Zero;
        private Vector3D _targetVel = Vector3D.Zero;

        private Dictionary<MyDetectedEntityInfo, float> _temp;
        private List<IMyTerminalBlock> _tempTermBlocks = new List<IMyTerminalBlock>();
        private List<MyDetectedEntityInfo> _threats, _obstacles;
        private MyThrustDriver _thrustDriver;
        private double _tolerance = .01;
        private ulong _totalTime;
        private int _travelTime;
        private Vector3D _waypoint = Vector3D.Zero; // Changed from Center to Waypoint

        public Program()
        {
            Runtime.UpdateFrequency = UpdateFrequency.Update1;
            _myWcApi = new WcPbApi();
            _myWcApi.Activate(Me);
            _myShApi = new ShPbApi(Me);
            _display = new DisplayManager();

            _profiler = new Profiler(60, Runtime);

            if (Me.CustomData == "")
                BasicConfig();
            Config();
        }

        public void Config()
        {
            MyIniParseResult result;
            if (!_ini.TryParse(Me.CustomData, out result))
                throw new Exception(result.ToString());
            _controllers1D = new List<Pid>
            {
                new Pid(_ini, "Yaw"),
                new Pid(_ini, "Pitch"),
                new Pid(_ini, "Roll"),
                new Pid(_ini, "E1Range"),
                new Pid(_ini, "F1Range"),
                new Pid(_ini, "Oversteer"),
                new Pid(_ini, "WaypointRange"), // Renamed from MaxCd
                new Pid(_ini, "E2Range")
            };
            _controllers3D = new List<Pi3D>
            {
                new Pi3D(_ini, "Thrust")
            };
            _engageRange = _ini.Get("Settings", "EngageRange").ToDouble();
            _ini.Get("Settings", "LoiterRange").ToDouble();
            _travelTime = _ini.Get("Timing", "Travel").ToInt32();
            _leadTime = _ini.Get("Timing", "Lead").ToInt32();
            _shootTime = _ini.Get("Timing", "Shoot").ToInt32();
            _followThroughTime = _ini.Get("Timing", "FollowThrough").ToInt32();
            _ini.Get("Timing", "Evade").ToInt32();
            _minFriendlyRange = _ini.Get("Settings", "MinFriendlyRange").ToDouble();
            _ini.Get("Settings", "Counter").ToInt64();
            _channel = _ini.Get("Settings", "Channel").ToString();

            // Parse GPS waypoint if provided
            var gpsString = _ini.Get("Settings", "Waypoint").ToString();
            if (!string.IsNullOrEmpty(gpsString))
                ParseGps(gpsString);
            else
                _hasWaypoint = false;

            _ini.Get("Settings", "WaypointRange").ToDouble();
            _speed = _ini.Get("Settings", "Speed").ToDouble();
            _jerkComp = _ini.Get("Settings", "JerkComp").ToDouble();
            _missileTolerance = _ini.Get("Settings", "MissileTolerance").ToDouble();
            var kExposure = _ini.Get("Priority", "kExposure").ToDouble();
            var kSize = _ini.Get("Priority", "kSize").ToDouble();
            var kThreat = _ini.Get("Priority", "kThreat").ToDouble();
            _selector = new MySelector(kExposure, kSize, kThreat, _waypoint, this);
            _tolerance = _ini.Get("Settings", "Tolerance").ToDouble();
            _shootNScoot = _ini.Get("Settings", "ShootNScoot").ToBoolean();
            _redirectTag = _ini.Get("Settings", "RedirectTag").ToString();
            if (string.IsNullOrEmpty(_redirectTag)) _redirectTag = "TargetRedirect";
            _allowRedirect = _ini.Get("Settings", "AllowRedirect").ToBoolean();
            _display.AddDebugInfo(
                $"Config read AllowRedirect: '{_ini.Get("Settings", "AllowRedirect").ToString()}' -> {_allowRedirect}");

            _ini.Clear();
            _tempTermBlocks.Clear();
            _tempTermBlocks = new List<IMyTerminalBlock>();
            GridTerminalSystem.GetBlocksOfType<IMyRemoteControl>(_tempTermBlocks);
            _remoteControl = _tempTermBlocks.First() as IMyRemoteControl;
            _gyroDriver = new MyGyroDriver(_controllers1D[0], _controllers1D[1], _controllers1D[2], GridTerminalSystem,
                _remoteControl);
            _thrustDriver = new MyThrustDriver(_controllers3D[0], GridTerminalSystem, _remoteControl);
            _comms = new DroneCommsObject(_channel, IGC);
            _redirectListener = IGC.RegisterBroadcastListener(_redirectTag);
            GetWeapons();
        }

        // GPS parsing method
        public void ParseGps(string gpsString)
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
                    _waypoint = new Vector3D(x, y, z);
                    _hasWaypoint = true;
                    _display.AddDebugInfo($"Waypoint set to: {_waypoint}");
                }
                else
                {
                    _hasWaypoint = false;
                    _display.AddDebugInfo("Invalid GPS format");
                }
            }
            catch
            {
                _hasWaypoint = false;
                _display.AddDebugInfo("Failed to parse GPS coordinates");
            }
        }

        // State machine transition logic
        private void UpdateStateMachine()
        {
            var previousMode = _currentMode;

            switch (_currentMode)
            {
                case Mode.Idle:
                    // Transition conditions from Idle
                    if (!_target.IsEmpty() && _mainWeapons.Count > 0)
                    {
                        TransitionToState(Mode.Lead);
                    }
                    else if (_hasWaypoint)
                    {
                        TransitionToState(Mode.Travel);
                    }

                    break;

                case Mode.Travel:
                    // Transition conditions from Travel
                    if (!_hasWaypoint && _target.IsEmpty())
                    {
                        TransitionToState(Mode.Idle);
                    }
                    else if (!_target.IsEmpty() && _mainWeapons.Count > 0)
                    {
                        // Check if we should engage
                        var targetRange = (_target.Position - Me.CubeGrid.GetPosition()).Length();
                        if (targetRange <= _engageRange * 1.2) // Give some margin
                        {
                            TransitionToState(Mode.Lead);
                        }
                    }

                    break;

                case Mode.Lead:
                    // Transition conditions from Lead
                    if (_target.IsEmpty())
                    {
                        TransitionToState(_hasWaypoint ? Mode.Travel : Mode.Idle);
                    }
                    else if (_stateTimer.Dn || (_shootNScoot && _myWcApi.IsWeaponReadyToFire(_mainWeapons.First())))
                    {
                        TransitionToState(Mode.Shoot);
                    }

                    break;

                case Mode.Shoot:
                    // Transition conditions from Shoot
                    if (_target.IsEmpty())
                    {
                        TransitionToState(_hasWaypoint ? Mode.Travel : Mode.Idle);
                    }
                    else if (_stateTimer.Dn || !_myWcApi.IsWeaponReadyToFire(_mainWeapons.First()))
                    {
                        TransitionToState(Mode.FollowThrough);
                    }

                    break;

                case Mode.FollowThrough:
                    // Transition conditions from FollowThrough
                    if (_target.IsEmpty())
                    {
                        TransitionToState(_hasWaypoint ? Mode.Travel : Mode.Idle);
                    }
                    else if (_stateTimer.Dn)
                    {
                        var targetRange = (_target.Position - Me.CubeGrid.GetPosition()).Length();
                        if (targetRange > _engageRange * 1.5)
                        {
                            TransitionToState(Mode.Lead); // Always re-engage if target exists
                        }
                        else
                        {
                            TransitionToState(Mode.Lead);
                        }
                    }

                    break;
            }

            if (previousMode != _currentMode)
            {
                _display.AddDebugInfo($"State changed: {previousMode} -> {_currentMode}");
            }
        }

        private void TransitionToState(Mode newMode)
        {
            // Exit current state
            switch (_currentMode)
            {
                case Mode.Shoot:
                    _shootOn = false;
                    break;
            }

            // Reset timer
            _stateTimer?.Reset();

            // Enter new state
            _currentMode = newMode;
            switch (newMode)
            {
                case Mode.Travel:
                    _stateTimer = new ThirdsTimer(_travelTime * 60);
                    break;
                case Mode.Lead:
                    _stateTimer = new ThirdsTimer(_leadTime * 60);
                    break;
                case Mode.Shoot:
                    _stateTimer = new ThirdsTimer(_shootTime * 60);
                    _shootOn = true;
                    break;
                case Mode.FollowThrough:
                    _stateTimer = new ThirdsTimer(_followThroughTime * 60);
                    break;
                case Mode.Idle:
                    _stateTimer = null;
                    break;
            }
        }

        public void Main(string argument, UpdateType updateSource)
        {
            // Add profiler update at the beginning of Main
            _profiler.Run();

            // Handle GPS argument input
            if (!string.IsNullOrEmpty(argument) && argument.StartsWith("GPS:"))
            {
                ParseGps(argument);
                _display.UpdateDisplay();
                Echo(_display.GetDisplayContent());
                return;
            }

            if (_run)
            {
                _totalTime++;
                _stateTimer?.Tick(true);

                // The efficient execution pattern from the old script
                if (_count % 3 == 0)
                {
                    // Update state machine and execute current state
                    UpdateStateMachine();
                    ExecuteCurrentState();
                }
                else if (_count % 3 == 1)
                {
                    _thrustDriver.Run();
                    _gyroDriver.Run();
                }
                else if (_count == 2)
                {
                    _target = PickTarget();
                }
                else if (_count == 5)
                {
                    // OPTIMIZED: Only update WC targets periodically
                    if (_wcTargetUpdateTimer++ >= WC_UPDATE_INTERVAL)
                    {
                        AssignTarget();
                        _wcTargetUpdateTimer = 0;
                    }

                    ShootMissiles();
                }
                else if (_count == 8)
                {
                    // OPTIMIZED: Only check IGC messages periodically
                    if (_igcCheckTimer++ >= IGC_CHECK_INTERVAL)
                    {
                        CheckMessages();
                        _igcCheckTimer = 0;
                    }
                }

                // Only update display data every 9th tick (when Count resets to 0)
                if (_count == 0)
                {
                    UpdateDisplayData();
                    _display.UpdateDisplay();
                    Echo(_display.GetDisplayContent());
                }

                _count++;
                if (_count >= 9) _count = 0;
            }
            else
            {
                // Standby mode - update every tick since it's lightweight
                _display.Clear();
                _display.AddStatusInfo("Drone standing by.");
                _display.AddStatusInfo("Run Permission: " + _runPerm);
                _display.AddStatusInfo("Launch in: " + _countdown.ToString("0.0") + " seconds");

                var message = _comms.RecieveMessages();
                _comms.ClearMessages();
                _display.AddStatusInfo("Message: " + message);

                // Check messages less frequently in standby too
                if (_igcCheckTimer++ >= IGC_CHECK_INTERVAL)
                {
                    CheckMessages();
                    _igcCheckTimer = 0;
                }

                _display.UpdateDisplay();
                Echo(_display.GetDisplayContent());

                if (message == "Begin" && !_run && !_runPerm)
                {
                    Config();
                    _countdown = new Random((int)Me.EntityId).Next(1, 20);
                    _runPerm = true;
                }
                else if (!string.IsNullOrEmpty(argument) && !_run && !_runPerm)
                {
                    _comms.SendMessage(argument);
                    Config();
                    _countdown = new Random((int)Me.EntityId).Next(1, 5);
                    _runPerm = true;
                }

                if (_runPerm && _countdown > 0 && !_run)
                    _countdown -= 1.0f / 60.0f;
                else if (_runPerm && _countdown <= 0 && !_run)
                    _run = true;
            }
        }

        private void ExecuteCurrentState()
        {
            switch (_currentMode)
            {
                case Mode.Idle:
                    Idle();
                    break;
                case Mode.Travel:
                    Travel();
                    break;
                case Mode.Lead:
                    Lead();
                    break;
                case Mode.Shoot:
                    Shoot();
                    break;
                case Mode.FollowThrough:
                    FollowThrough();
                    break;
            }
        }

        // New Idle state implementation
        public void Idle()
        {
            // Minimal thrust to stop movement
            _thrustDriver.Load(Vector3D.Zero);

            // Keep orientation stable
            var forward = _thrustDriver.ForwardBlock.WorldMatrix.Forward;
            var up = _thrustDriver.ForwardBlock.WorldMatrix.Up;
            _gyroDriver.Load(forward, up);

            // Still check for targets
            LocateObjectives();
        }

        private void UpdateDisplayData()
        {
            // Core status information
            var currentWcFocus = _myWcApi.GetAiFocus(Me.CubeGrid.EntityId, 0);
            var targetName = currentWcFocus.EntityId != 0 ? currentWcFocus.Name : _target.Name ?? "None";
            _display.SetTargetInfo(targetName);
            _display.SetCurrentMode(_currentMode.ToString() + (_stateTimer != null ? " " + _stateTimer.Acc : ""));
            _display.SetShieldInfo(_myShApi.GetShieldPercent().ToString("P0"));

            // Waypoint information
            if (_hasWaypoint)
            {
                var distToWaypoint = (_waypoint - Me.CubeGrid.GetPosition()).Length();
                _display.SetWaypointDistance(distToWaypoint);
            }

            // Shooting data
            if (_currentMode == Mode.Shoot || _currentMode == Mode.Lead)
                _display.SetShootingData(_shootAngle, _shootDisplacement);

            // Use the new profiler for performance data
            var perfData = FormatPerformanceData();
            _display.SetPerformanceData(perfData);
        }

        private string FormatPerformanceData()
        {
            var sb = new StringBuilder();

            // Current tick info
            sb.AppendLine($"Instructions: {Runtime.CurrentInstructionCount} / {Runtime.MaxInstructionCount}");
            sb.AppendLine($"Max Instructions: {_maxInstructions} / {Runtime.MaxInstructionCount}");

            if (_perfInstructions.Count > 0)
            {
                var avgInstr = _perfInstructions.Where(x => x > 0).DefaultIfEmpty(0).Average();
                sb.AppendLine($"Avg Instructions: {Math.Floor(avgInstr)} / {Runtime.MaxInstructionCount}");
            }

            sb.AppendLine();

            // Use Profiler data for runtime tracking
            sb.AppendLine($"Last Runtime: {Runtime.LastRunTimeMs:N3} ms");
            sb.AppendLine($"Max Runtime: {_profiler.MaxMs:N3} ms");
            sb.AppendLine($"Min Runtime: {_profiler.MinMs:N3} ms");
            sb.AppendLine($"Avg Runtime: {_profiler.AverageMs:N3} ms");

            sb.AppendLine();
            sb.AppendLine("Instructions per Method:");

            foreach (var name in _perfKnownKeys)
            {
                var val = _perfMethods.ContainsKey(name) ? _perfMethods[name] : 0;
                sb.AppendLine($"- {name}: {val}");
            }

            // Add some useful diagnostics
            sb.AppendLine();
            sb.AppendLine($"Count Cycle: {_count}");
            sb.AppendLine($"State: {_currentMode}");
            sb.AppendLine($"Total Time: {_totalTime}");

            return sb.ToString();
        }

        public void Travel()
        {
            LocateObjectives();

            var vForward = _thrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var vNmeRange = _target.Position - Me.CubeGrid.GetPosition();
            var vFndrange = _obstacle.Position - Me.CubeGrid.GetPosition();

            // Use CONSISTENT range target - don't switch between Loiter and Engage
            var targetRange = _engageRange; // Or LoiterRange - pick ONE and stick with it

            // Simplified range control - primary goal
            _controllers1D[3].Load(targetRange, vNmeRange.Length());
            var rangeError = _controllers1D[3].Run();

            // Friendly avoidance - secondary goal
            _controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + _minFriendlyRange));
            var avoidanceForce = _controllers1D[4].Run();

            // Keep the original movement structure but with better balance
            var moveDirection = Vector3D.Zero;

            // Calculate all the forces like the original, but with better tuning
            var eForward = Math.Max(0, (_speed - vForward.Length()) * 0.2); // Gentler forward thrust
            var eNmeRange = rangeError * 1.0; // Reduced range control aggressiveness  
            var eFndrange = avoidanceForce;
            var eEvade = 0.5; // Much reduced orbital movement

            if (double.IsNaN(eNmeRange)) eNmeRange = 0;
            if (double.IsNaN(eFndrange)) eFndrange = 0;

            // Apply forces using original logic (which was working)
            if (!_startup)
            {
                if (!double.IsNaN(vForward.X) && !vForward.IsZero())
                    moveDirection += Vector3D.Normalize(vForward) * eForward;
                else
                    moveDirection += _thrustDriver.ForwardBlock.WorldMatrix.Forward * eForward;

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
                moveDirection = _thrustDriver.ForwardBlock.WorldMatrix.Forward;
            }

            // Normalize and apply speed limit
            if (!moveDirection.IsZero()) moveDirection = Vector3D.Normalize(moveDirection);

            // Reduced speed for better control
            var motionVector = moveDirection * (_speed * 0.7); // Reduced from full speed
            _thrustDriver.Load(motionVector);

            // Simplified orientation control
            _controllers1D[5].Load(0, _thrustDriver.Error.Length());
            var oversteer = _controllers1D[5].Run();

            var tangent = Vector3D.Zero;
            if (_thrustDriver.ForwardBlock.GetShipSpeed() > _speed / 3) // Reduced startup threshold
                _startup = false;

            if (!_startup)
            {
                tangent = Vector3D.Normalize(vForward + Vector3D.Normalize(-_thrustDriver.Error) * oversteer);
                var normal = Vector3D.Cross(vForward, _target.Position - Me.CubeGrid.GetPosition());
                normal = Vector3D.Normalize(normal);
                _gyroDriver.Load(tangent, normal);
            }
        }

        public void Lead()
        {
            LocateObjectives();

            if (_mainWeapons.Count == 0 || !_mainWeapons.First().IsFunctional || _target.IsEmpty())
            {
                Travel();
                return;
            }

            var currentRange = (_target.Position - Me.CubeGrid.GetPosition()).Length();

            // Targeting calculations with proper null checks
            var timeDelta = (int)(_totalTime - _lastTime);
            _lastPos = _targetPos;

            // Add safety checks for WC API call
            Vector3D? predictedPos = null;
            try
            {
                // Check if we have a valid weapon and target before calling WC API
                if (_mainWeapons.First() != null &&
                    _mainWeapons.First().IsFunctional &&
                    _target.EntityId != 0 &&
                    _mainWepMap != null &&
                    _mainWepMap.Count > 0)
                    predictedPos = _myWcApi.GetPredictedTargetPosition(_mainWeapons.First(), _target.EntityId,
                        _mainWepMap.First().Value);
            }
            catch (Exception ex)
            {
                // Only echo errors occasionally to avoid spam
                if (_count % 30 == 0)
                    _display.AddDebugInfo($"WC API Error: {ex.Message}");
                predictedPos = null;
            }

            // Use predicted position if valid, otherwise fall back to actual target position
            _targetPos = predictedPos ?? _target.Position;

            _lastVel = _targetVel;
            _targetVel = _targetPos - _lastPos;
            _lastAcc = _targetAcc;
            _targetAcc = _targetVel - _lastVel;
            _targetJrk = _targetAcc - _lastAcc;

            _lpf.Enqueue(_targetJrk.Length());
            if (_lpf.Count() > 15)
                _lpf.Dequeue();
            _jerkLpfVector = Vector3D.Zero;
            foreach (var x in _lpf)
                _jerkLpfVector += x;
            if (_lpf.Count() > 0)
                _jerkLpfVector = _jerkLpfVector / _lpf.Count();

            // CONSISTENT movement - use same logic as Travel() but with EngageRange
            var vForward = _thrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var vNmeRange = _target.Position - Me.CubeGrid.GetPosition();
            var vFndrange = _obstacle.Position - Me.CubeGrid.GetPosition();

            // Same range control as Travel() - NO SWITCHING
            _controllers1D[3].Load(_engageRange, vNmeRange.Length());
            var rangeError = _controllers1D[3].Run();

            _controllers1D[4].Load(0, Math.Exp(-vFndrange.Length() + _minFriendlyRange));
            var avoidanceForce = _controllers1D[4].Run();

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
                moveDirection += _thrustDriver.ForwardBlock.WorldMatrix.Forward * eForward;

            if (!double.IsNaN(vNmeRange.X) && !vNmeRange.IsZero())
                moveDirection += Vector3D.Normalize(vNmeRange) * -eNmeRange;

            if (!double.IsNaN(vFndrange.X) && !vFndrange.IsZero())
                moveDirection += Vector3D.Normalize(vFndrange) * -eFndrange;

            if (!double.IsNaN(vEvade.X) && !vForward.IsZero())
                moveDirection += vEvade * eEvade;

            if (!moveDirection.IsZero()) moveDirection = Vector3D.Normalize(moveDirection);

            // Reduced speed for better control
            var motionVector = moveDirection * _speed * 0.7; // Reduced from full speed
            _thrustDriver.Load(motionVector);

            // Aiming logic (keep existing)
            _leadPoint = Me.CubeGrid.GetPosition() - _targetPos;
            if (_jerkComp != 0)
                _leadPoint += Math.Pow(vNmeRange.Length() * _jerkComp, 3) * (1 / 6) * _jerkLpfVector;

            var tangent = Vector3D.Normalize(_leadPoint);
            var normal = Vector3D.Zero;
            _gyroDriver.Load(tangent, normal);

            // Add safety check for weapon ready state
            var weaponReady = false;
            try
            {
                if (_mainWeapons.First() != null && _mainWeapons.First().IsFunctional)
                    weaponReady = _myWcApi.IsWeaponReadyToFire(_mainWeapons.First());
            }
            catch
            {
                weaponReady = false;
            }
        }

        public void Shoot()
        {
            Lead();

            var found = LocateObjectives();
            var targetVec = _leadPoint;
            targetVec = Vector3D.Normalize(targetVec);
            var aimVector = _thrustDriver.ForwardBlock.WorldMatrix.Forward;
            var angle = Math.Abs(Math.Acos(Vector3D.Dot(targetVec, aimVector)) - MathHelper.Pi);
            var displ = angle * (_target.Position - Me.WorldMatrix.Translation).Length();
            _shootAngle = MathHelper.ToDegrees(angle);
            _shootDisplacement = displ;

            try
            {
                // More forgiving shooting conditions to compensate for choppy movement
                var shouldShoot = false;

                // Primary condition: Good alignment and low jerk
                if (_shootOn && displ < _tolerance && _jerkLpfVector.Length() < 4)
                    shouldShoot = true;
                // Secondary condition: Acceptable alignment with very low jerk (for when movement is steady)
                else if (_shootOn && displ < _tolerance * 2 && _jerkLpfVector.Length() < 1.5)
                    shouldShoot = true;
                // Tertiary condition: WeaponCore thinks we're aligned (trust WC's calculations)
                else if (_shootOn && _mainWeapons.Count > 0 && _mainWepMap != null && _mainWepMap.Count > 0)
                    try
                    {
                        if (_myWcApi.IsTargetAligned(_mainWeapons.First(), _target.EntityId, _mainWepMap.First().Value))
                            shouldShoot = true;
                    }
                    catch
                    {
                        // Ignore WC API errors, fall back to our calculations
                    }

                if (shouldShoot)
                    foreach (var weapon in _mainWeapons)
                        if (weapon.IsFunctional)
                            _myWcApi.FireWeaponOnce(weapon);
            }
            catch (Exception e)
            {
                _display.AddDebugInfo("Shoot error: " + e.Message);
            }
        }

        public void FollowThrough()
        {
            Lead();
        }

        public MyDetectedEntityInfo PickTarget()
        {
            var lastId = _target.EntityId;
            var defaultEnt = new MyDetectedEntityInfo();

            // FIRST: Check if WeaponCore has an AI focus 
            var wcFocus = _myWcApi.GetAiFocus(Me.CubeGrid.EntityId, 0);
            if (wcFocus.EntityId != 0)
            {
                // Only add debug info if target changed
                if (wcFocus.EntityId != lastId)
                    _display.AddDebugInfo($"Using WC AI Focus: {wcFocus.Name} (ID: {wcFocus.EntityId})");

                // Reset PID controllers if target changed
                if (wcFocus.EntityId != lastId)
                    foreach (var controller in _controllers1D)
                        controller.Reset();

                return wcFocus; // WC AI focus is absolute priority
            }

            // SECOND: Check for priority target from communications
            if (_priorityTarget != 0)
            {
                if (_threats.Count == 0)
                {
                    if (_obstacles.Count == 0)
                        return defaultEnt;
                    return _obstacles.First();
                }

                _temp?.Clear();
                _temp = new Dictionary<MyDetectedEntityInfo, float>();
                _myWcApi.GetSortedThreats(_mainWeapons.First(), _temp);

                // Look for the priority target in the threats list
                foreach (var target in _temp)
                    if (target.Key.EntityId == _priorityTarget)
                    {
                        // Only add debug info if target changed
                        if (target.Key.EntityId != lastId)
                            _display.AddDebugInfo(
                                $"Using Priority Target: {target.Key.Name} (ID: {target.Key.EntityId})");

                        if (target.Key.EntityId != lastId)
                            foreach (var controller in _controllers1D)
                                controller.Reset();

                        return target.Key;
                    }
            }

            // THIRD: Fall back to automatic selection only if no WC focus and no priority
            if (_threats.Count == 0)
                if (_obstacles.Count == 0)
                    return defaultEnt;
                else
                    return _obstacles.First();

            _temp?.Clear();
            _temp = new Dictionary<MyDetectedEntityInfo, float>();
            _myWcApi.GetSortedThreats(_mainWeapons.First(), _temp);
            _selector.GetCoT(_temp);
            _selector.GetValues(_temp);

            double closestObstacle = 1000000;
            foreach (var obstacle in _threats)
            {
                var dist = obstacle.Position - Me.CubeGrid.GetPosition();
                if (dist.Length() < closestObstacle)
                {
                    closestObstacle = dist.Length();
                    _obstacle = obstacle;
                }
            }

            var newTarget = _selector.SelectTarget();

            if (newTarget.EntityId != lastId)
            {
                foreach (var controller in _controllers1D)
                    controller.Reset();

                // Only add debug info when target actually changes
                _display.AddDebugInfo($"Auto-selected target: {newTarget.Name} (ID: {newTarget.EntityId})");
            }

            return newTarget;
        }

        public bool LocateObjectives()
        {
            var found = false;
            _temp?.Clear();
            _temp = new Dictionary<MyDetectedEntityInfo, float>();
            //check if the main gun still exists
            /*   foreach (var weapon in MainWeapons)
                   if (!weapon.IsFunctional)
                       MainWeapons.Remove(weapon); */

            // Safety check for weapons
            if (_mainWeapons.Count == 0)
            {
                GetWeapons(); // Try to reload weapons
                if (_mainWeapons.Count == 0)
                    return false; // No weapons available
            }

            // Remove broken weapons
            for (var i = _mainWeapons.Count - 1; i >= 0; i--)
                if (!_mainWeapons[i].IsFunctional)
                    _mainWeapons.RemoveAt(i);

            if (_mainWeapons.Count == 0)
                return false;
            _myWcApi.GetSortedThreats(_mainWeapons.First(), _temp);
            _threats?.Clear();
            _obstacles?.Clear();
            _threats = new List<MyDetectedEntityInfo>();
            _obstacles = new List<MyDetectedEntityInfo>();
            foreach (var ent in _temp)
            {
                if (ent.Key.Relationship == MyRelationsBetweenPlayerAndBlock.Enemies &&
                    ent.Key.Type == MyDetectedEntityType.LargeGrid)
                    _threats.Add(ent.Key);
                else if (ent.Key.Relationship != MyRelationsBetweenPlayerAndBlock.Enemies &&
                         ent.Key.Type == MyDetectedEntityType.LargeGrid)
                    _obstacles.Add(ent.Key);
                if (ent.Key.EntityId == _target.EntityId)
                    _target = ent.Key;
                else if (ent.Key.EntityId == _obstacle.EntityId)
                    _obstacle = ent.Key;
            }

            return found;
        }

        public void AssignTarget()
        {
            if (_target.EntityId != 0)
            {
                // Only set WC targets for weapons, don't override the AI focus
                // The AI focus should already be set by the player/WC system
                foreach (var weapon in _mainWeapons)
                    _myWcApi.SetWeaponTarget(weapon, _target.EntityId);
                foreach (var weapon in _missWeapons)
                    _myWcApi.SetWeaponTarget(weapon, _target.EntityId);
            }
        }

        public void CheckMessages()
        {
            // Handle regular drone communications
            _comms.RecieveMessages();

            // Only process if we have messages
            if (_comms.Messages.Count > 0)
            {
                foreach (var message in _comms.Messages)
                {
                    var messageType = message.Split(':')[0];
                    if (messageType.ToLower() == "Priority".ToLower())
                    {
                        var name = message.Split(':')[1];
                        if (name == "0")
                            _priorityTarget = 0;
                        foreach (var target in _threats)
                            if (target.Name.Contains(name))
                                _priorityTarget = target.EntityId;
                    }
                    else if (messageType.ToLower() == "Range".ToLower())
                    {
                        var name = message.Split(':')[1];
                        double a = 0;
                        double.TryParse(name, out a);
                        if (a != 0)
                            _engageRange = a;
                    }
                    else if (messageType.ToLower() == "AllowRedirect".ToLower())
                    {
                        _allowRedirect = !_allowRedirect;
                        _display.AddDebugInfo($"Allow Target Redirects: {_allowRedirect}");
                    }
                    else if (messageType.ToLower() == "GPS".ToLower() && message.Contains(":"))
                    {
                        // Handle GPS command through IGC
                        var gpsData = message.Substring(4); // Remove "GPS:" prefix
                        ParseGps("GPS:" + gpsData);
                    }
                }

                _comms.ClearMessages();
            }

            // Handle target redirect messages - only if enabled
            if (_allowRedirect && _redirectListener.HasPendingMessage)
            {
                while (_redirectListener.HasPendingMessage)
                {
                    var redirectMsg = _redirectListener.AcceptMessage();

                    if (redirectMsg.Tag == _redirectTag)
                    {
                        // Check what type of data we received
                        if (redirectMsg.Data is string)
                        {
                            // Handle string commands
                            string command = (string)redirectMsg.Data;

                            if (command == "Begin" && !_run && !_runPerm)
                            {
                                Config();
                                _countdown = new Random((int)Me.EntityId).Next(1, 20);
                                _runPerm = true;
                            }
                            else if (command == "Stop")
                            {
                                _run = false;
                                _runPerm = false;
                            }
                        }
                        else if (redirectMsg.Data is long)
                        {
                            // Handle target redirects (EntityID)
                            var targetId = (long)redirectMsg.Data;
                            var success = _myWcApi.SetAiFocus(Me, targetId);
                            _priorityTarget = targetId;
                        }
                    }
                }
            }
        }

        public void ShootMissiles()
        {
            if (!_hasMissiles)
                return;
            var meVel = _thrustDriver.ForwardBlock.GetShipVelocities().LinearVelocity;
            var mePos = Me.WorldMatrix.Translation;
            var closestApproach = ClosestApproach(mePos, meVel, _target.Position, _target.Velocity);
            if (_missWeapons.Count == 0)
                return;
            if (_target.EntityId != 0)
                if (closestApproach < _missileTolerance)
                    if (_missWeapons.First().IsFunctional)
                        if (_myWcApi.IsWeaponReadyToFire(_missWeapons.First()))
                            foreach (var weapon in _missWeapons)
                                if (weapon.IsFunctional)
                                    _myWcApi.FireWeaponOnce(weapon);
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
            _mainWepMap = new Dictionary<string, int>(); // Initialize here
            _myWcApi.GetAllCoreTurrets(tempWeapons);
            var definitionSubIds = new List<string>();
            tempWeapons.ForEach(d => definitionSubIds.Add(d.SubtypeName));

            //GetMain fixed launchers
            _mainWeapons.Clear(); // Clear before adding
            var mainGroup = GridTerminalSystem.GetBlockGroupWithName("Main");
            if (mainGroup != null) mainGroup.GetBlocks(_mainWeapons);

            //GetMain Missile launchers
            _missWeapons.Clear(); // Clear before adding
            var missGroup = GridTerminalSystem.GetBlockGroupWithName("Miss");
            if (missGroup != null)
            {
                missGroup.GetBlocks(_missWeapons);
                _hasMissiles = true;
            }

            // Only try to get weapon map if we have weapons
            if (_mainWeapons.Count > 0 && _mainWeapons.First() != null)
                try
                {
                    _myWcApi.GetBlockWeaponMap(_mainWeapons.First(), _mainWepMap);
                }
                catch
                {
                    _display.AddDebugInfo("Failed to get weapon map");
                    _mainWepMap = new Dictionary<string, int>(); // Ensure it's not null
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
            private string _currentMode;
            private readonly List<string> _debugInfo;
            private readonly StringBuilder _displayContent;
            private bool _hasWaypointDistance;
            private string _performanceData;
            private string _shieldInfo;
            private double _shootAngle;
            private double _shootDisplacement;
            private readonly List<string> _statusInfo;
            private string _targetInfo;
            private double _waypointDistance;

            public DisplayManager()
            {
                _displayContent = new StringBuilder();
                _statusInfo = new List<string>();
                _debugInfo = new List<string>();
                _targetInfo = "None";
                _currentMode = "Unknown";
                _shieldInfo = "Unknown";
                _hasWaypointDistance = false;
                _shootAngle = 0;
                _shootDisplacement = 0;
                _performanceData = "No performance Information available!";
            }

            public void Clear()
            {
                _statusInfo.Clear();
                _debugInfo.Clear();
                _hasWaypointDistance = false;
            }

            public void SetTargetInfo(string target)
            {
                _targetInfo = target;
            }

            public void SetCurrentMode(string mode)
            {
                _currentMode = mode;
            }

            public void SetShieldInfo(string shield)
            {
                _shieldInfo = shield;
            }

            public void SetWaypointDistance(double distance)
            {
                _waypointDistance = distance;
                _hasWaypointDistance = true;
            }

            public void SetShootingData(double angle, double displacement)
            {
                _shootAngle = angle;
                _shootDisplacement = displacement;
            }

            public void SetPerformanceData(string perfData)
            {
                _performanceData = perfData;
            }

            public void AddStatusInfo(string info)
            {
                _statusInfo.Add(info);
            }

            public void AddDebugInfo(string info)
            {
                // Limit debug info to prevent spam and only add unique recent messages
                if (_debugInfo.Count > 0 && _debugInfo.Last() == info)
                    return; // Don't add duplicate consecutive messages

                _debugInfo.Add(info);

                // Keep only the last 5 debug messages
                if (_debugInfo.Count > 5)
                    _debugInfo.RemoveAt(0);
            }

            public void UpdateDisplay()
            {
                _displayContent.Clear();

                // Primary status information
                _displayContent.AppendLine($"Target: {_targetInfo}");
                _displayContent.AppendLine($"Current Mode: {_currentMode}");
                _displayContent.AppendLine($"Shield: {_shieldInfo}");

                // Waypoint information if available
                if (_hasWaypointDistance) _displayContent.AppendLine($"Waypoint Distance: {_waypointDistance:N0}m");

                // Shooting data
                _displayContent.AppendLine($"Angle: {_shootAngle:N3}");
                _displayContent.AppendLine($"Displacement: {_shootDisplacement:N3}");

                // Additional status information
                foreach (var info in _statusInfo) _displayContent.AppendLine(info);

                // Debug information (only show a few recent ones to avoid spam)
                if (_debugInfo.Count > 0)
                {
                    _displayContent.AppendLine("\n=== DEBUG ===");
                    var debugCount = Math.Min(3, _debugInfo.Count);
                    for (var i = _debugInfo.Count - debugCount; i < _debugInfo.Count; i++)
                        _displayContent.AppendLine(_debugInfo[i]);
                }

                // Performance data
                _displayContent.AppendLine("\n=== PERFORMANCE ===");
                _displayContent.Append(_performanceData);
            }

            public string GetDisplayContent()
            {
                return _displayContent.ToString();
            }
        }

        public class MySelector
        {
            private Vector3D _coT = Vector3D.Zero;

            private MyGridProgram _program;
            private readonly Vector3D _referencePoint = Vector3D.Zero; // Changed from Center to ReferencePoint

            private List<MyTuple<double, double, double, double, MyDetectedEntityInfo>> _vals =
                new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();

            public MySelector(double kExposure, double kSize, double kThreat, Vector3D referencePoint,
                MyGridProgram program)
            {
                KExposure = kExposure;
                KSize = kSize;
                KThreat = kThreat;
                _referencePoint = referencePoint;
                _program = program;
            }

            public double KExposure { get; }
            public double KSize { get; }
            public double KThreat { get; }

            public void GetCoT(Dictionary<MyDetectedEntityInfo, float> targetList)
            {
                _coT = Vector3D.Zero;
                foreach (var target in targetList)
                    _coT += target.Key.Position;
                _coT = _coT / targetList.Count;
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
                _vals?.Clear();
                _vals = new List<MyTuple<double, double, double, double, MyDetectedEntityInfo>>();
                foreach (var target in targetList)
                    if (target.Key.Relationship == MyRelationsBetweenPlayerAndBlock.Enemies)
                    {
                        exposure = (target.Key.Position - _coT).Length();
                        size = target.Key.BoundingBox.Volume;
                        threat = target.Value;
                        cd = (target.Key.Position - _referencePoint).Length();
                        _vals.Add(new MyTuple<double, double, double, double, MyDetectedEntityInfo>(exposure, size,
                            threat,
                            cd, target.Key));
                    }
            }

            public MyDetectedEntityInfo SelectTarget()
            {
                double maxexposure = 0, maxsize = 0, maxthreat = 0, maxcd = 0;
                double minexposure = 0, minsize = 0, minthreat = 0, mincd = 0;
                var first = true;
                foreach (var target in _vals)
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
                foreach (var target in _vals)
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
            public bool Dn { get; private set; }

            public bool Tick(bool enabled)
            {
                if (enabled)
                {
                    Acc++;
                    Dn = false;
                }
                else
                {
                    Acc = 0;
                    Dn = false;
                }

                if (Acc >= Pre)
                {
                    Dn = true;
                }

                return Dn;
            }

            public void Reset()
            {
                Acc = 0;
                Dn = false;
            }
        }

        public class DroneCommsObject
        {
            private readonly string _broadcastTag = "";
            private readonly IMyIntergridCommunicationSystem _igc;
            public List<string> Messages = new List<string>();

            public DroneCommsObject(string broadcastTag, IMyIntergridCommunicationSystem igc)
            {
                _broadcastTag = broadcastTag;
                _igc = igc;
            }

            public string RecieveMessages()
            {
                //from Malware / Wicorel: IGC-Example-1-Simple-Echo-Example
                //update the list of messages, if the user only wants message 1 return that
                IMyBroadcastListener myBroadcastListener;
                myBroadcastListener = _igc.RegisterBroadcastListener(_broadcastTag);
                myBroadcastListener.SetMessageCallback(_broadcastTag);
                while (myBroadcastListener.HasPendingMessage)
                {
                    var myIgcMessage = myBroadcastListener.AcceptMessage();
                    if (myIgcMessage.Tag == _broadcastTag)
                        // This is our tag
                        if (myIgcMessage.Data is string)
                            if (myIgcMessage.Data.ToString() != "")
                                Messages.Add(myIgcMessage.Data.ToString());
                }

                if (Messages.Count > 0) return Messages.First();

                return "";
            }

            public void SendMessage(string message)
            {
                //from Malware / Wicorel: IGC-Example-1-Simple-Echo-Example
                if (message != "") _igc.SendBroadcastMessage(_broadcastTag, message);
            }

            public void ClearMessages()
            {
                Messages.Clear();
            }
        }

        public class MyThrustDriver
        {
            private readonly Pi3D _thrust;
            private readonly List<IMyThrust> _thrusters = new List<IMyThrust>();
            public IMyRemoteControl ForwardBlock { get; private set; }
            public Vector3D Error { get; private set; }

            internal MyThrustDriver(Pi3D thrust, IMyGridTerminalSystem gts, IMyRemoteControl forwardBlock)
            {
                _thrust = thrust;
                gts.GetBlocksOfType(_thrusters);
                ForwardBlock = forwardBlock;
            }

            internal void Load(Vector3D sp)
            {
                var velocityPv = ForwardBlock.GetShipVelocities().LinearVelocity;
                Error = velocityPv - sp;
                _thrust.Load(Vector3D.Zero, Error);
            }

            internal void Run()
            {
                // Use the current target (updated every tick by movement control)
                var thrustVector = _thrust.Run();

                foreach (var thruster in _thrusters)
                {
                    var thrusterDot = Vector3D.Dot(thruster.WorldMatrix.Backward, thrustVector);
                    if (thrusterDot > 0)
                        thruster.ThrustOverridePercentage = (float)Math.Min(thrusterDot, 1.0);
                    else
                        thruster.ThrustOverridePercentage = 0f;
                }
            }
        }

        public class MyGyroDriver
        {
            private readonly Pid _yaw;
            private readonly Pid _pitch;
            private readonly Pid _roll;
            private readonly IMyGyro _masterGyro; // Single control gyro
            private readonly List<IMyGyro> _allGyros = new List<IMyGyro>(); // For turning on/off
            public IMyTerminalBlock ForwardBlock;

            public MyGyroDriver(Pid yaw, Pid pitch, Pid roll, IMyGridTerminalSystem gts, IMyRemoteControl forwardBlock)
            {
                _pitch = pitch;
                _yaw = yaw;
                _roll = roll;
                gts.GetBlocksOfType(_allGyros);
                ForwardBlock = forwardBlock;

                // Find the master gyro - prefer one aligned with the forward block
                _masterGyro = FindBestGyro(forwardBlock);

                // Enable override on master, disable on others
                foreach (var gyro in _allGyros)
                {
                    if (gyro == _masterGyro)
                    {
                        gyro.GyroOverride = true;
                    }
                    else
                    {
                        gyro.GyroOverride = false;
                    }
                }
            }

            private IMyGyro FindBestGyro(IMyRemoteControl forwardBlock)
            {
                // Try to find a gyro aligned with the forward block
                foreach (var gyro in _allGyros)
                {
                    if (gyro.IsFunctional &&
                        Vector3D.Dot(gyro.WorldMatrix.Forward, forwardBlock.WorldMatrix.Forward) > 0.9)
                    {
                        return gyro;
                    }
                }

                // Fallback to first functional gyro
                return _allGyros.FirstOrDefault(g => g.IsFunctional) ?? _allGyros.FirstOrDefault();
            }

            public void ApplyGyroOverride(Vector3D rotationVec)
            {
                if (_masterGyro == null || !_masterGyro.IsFunctional) return;

                // OPTIMIZED: Only transform for the master gyro
                rotationVec = new Vector3D(-rotationVec.X, rotationVec.Y, rotationVec.Z);
                var relativeRotationVec = Vector3D.TransformNormal(rotationVec, ForwardBlock.WorldMatrix);
                var transformedRotationVec =
                    Vector3D.TransformNormal(relativeRotationVec, Matrix.Transpose(_masterGyro.WorldMatrix));

                _masterGyro.Pitch = (float)MathHelper.Clamp(transformedRotationVec.X, -1f, 1f);
                _masterGyro.Yaw = (float)MathHelper.Clamp(transformedRotationVec.Y, -1f, 1f);
                _masterGyro.Roll = (float)MathHelper.Clamp(transformedRotationVec.Z, -1f, 1f);
            }

            internal void Load(Vector3D tangentVector, Vector3D nearNormalVector)
            {
                // OPTIMIZED: Direct calculation without extra transformations
                var biTangentVector = Vector3D.Cross(tangentVector, nearNormalVector);
                var normalVector = Vector3D.Cross(tangentVector, biTangentVector);
                var transformedTangent =
                    Vector3D.TransformNormal(tangentVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));
                var transformedNormal =
                    Vector3D.TransformNormal(normalVector, MatrixD.Transpose(ForwardBlock.WorldMatrix));

                var pitchError = Math.Atan(transformedTangent.Y);
                var yawError = Math.Atan(transformedTangent.X);
                var rollError = Math.Atan(transformedNormal.X);

                _yaw.Load(0, yawError);
                _pitch.Load(0, pitchError);
                _roll.Load(0, rollError);
            }

            internal void Run()
            {
                var gyroRpms = Vector3D.Zero;
                gyroRpms.X = _pitch.Run();
                gyroRpms.Y = _yaw.Run();
                gyroRpms.Z = _roll.Run();

                ApplyGyroOverride(gyroRpms);
            }
        }

        public class Pid
        {
            private double _error, _last, _acc, _ac2;

            public Pid(MyIni ini, string name)
            {
                Kp = ini.Get(name, "Kp").ToDouble();
                Ki = ini.Get(name, "Ki").ToDouble();
                Ki2 = ini.Get(name, "Ki2").ToDouble();
                Kd = ini.Get(name, "Kd").ToDouble();
                PosClamp = ini.Get(name, "Clamp").ToDouble();
                NegClamp = -ini.Get(name, "Clamp").ToDouble();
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
                _error = sp - pv;
                if (_error > 1000000)
                    _error = 1000000;
                else if (_error < -1000000)
                    _error = -1000000;
            }

            public double Run()
            {
                Cv = 0;
                Cv += _error * Kp;
                Cv += _acc * Ki;
                var dir = _error * Kp - _last;
                _last = _error * Kp;
                Cv += dir * Kd;
                if (Cv + (_acc + _error) * Ki > PosClamp && Ki != 0)
                {
                    _acc = (PosClamp - Cv) / Ki;
                    return Cv + _acc * Ki;
                }

                if (Cv + (_acc + _error) * Ki < NegClamp && Ki != 0)
                {
                    _acc = (NegClamp - Cv) / Ki;
                    return Cv + _acc * Ki;
                }

                _acc += _error;
                _ac2 += _acc;
                if (double.IsInfinity(_acc) || double.IsNaN(_acc))
                    _acc = 0;
                return Cv + _ac2 * Ki2;
            }

            public void Reset()
            {
                _acc = 0;
                _ac2 = 0;
                _last = 0;
            }
        }

        public class Pi3D
        {
            private Vector3D _error, _last, _acc;

            public Pi3D(MyIni ini, string name)
            {
                Kp = ini.Get(name, "Kp").ToDouble();
                Ki = ini.Get(name, "Ki").ToDouble();
                Kd = ini.Get(name, "Kd").ToDouble();
                Clamp = ini.Get(name, "Clamp").ToDouble();
            }

            public double Kp { get; }
            public double Ki { get; }
            public double Kd { get; }
            public double Clamp { get; }
            public Vector3D Cv { get; private set; }

            public void Load(Vector3D sp, Vector3D pv)
            {
                _error = sp - pv;
            }

            public Vector3D Run()
            {
                Cv = Vector3D.Zero;
                Cv += _error * Kp;
                Cv += _acc * Ki;
                var dir = _error * Kp - _last;
                _last = _error * Kp;
                Cv += dir * Kd;
                if (Cv.Length() > Clamp)
                    return Cv;
                _acc += _error;
                return Cv;
            }

            public void Reset()
            {
                _acc = Vector3D.Zero;
            }
        }

        public class WcPbApi
        {
            private Func<IMyTerminalBlock, long, int, bool> _canShootTarget;
            private Func<IMyTerminalBlock, float> _currentPowerConsumption;
            private Action<IMyTerminalBlock, bool, int> _fireWeaponOnce;
            private Func<IMyTerminalBlock, int, string> _getActiveAmmo;

            public Func<long, int, MyDetectedEntityInfo> GetAiFocus;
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
                _getSortedThreatsById;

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
                AssignMethod(delegates, "GetSortedThreatsByID", ref _getSortedThreatsById);
                AssignMethod(delegates, "GetObstructions", ref _getObstructions);
                AssignMethod(delegates, "GetAiFocus", ref GetAiFocus);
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
            public void GetSortedThreatsById(IMyTerminalBlock pBlock,
                IDictionary<long, MyDetectedEntityInfo> collection)
            {
                _getSortedThreatsById?.Invoke(pBlock, collection);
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
            public MyDetectedEntityInfo? _GetAiFocus(long shooter, int priority = 0)
            {
                return GetAiFocus?.Invoke(shooter, priority);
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
            ///  <param name="weaponId"></param>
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
                return _getPredictedTargetPos?.Invoke(weapon, targetEnt, weaponId);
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
                return _getActiveAmmo?.Invoke(weapon, weaponId);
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
                return _rayIntersectShield?.Invoke(_block, ray);
            }

            public Vector3D? LineIntersectShield(LineD line)
            {
                return _lineIntersectShield?.Invoke(_block, line);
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
                return _getShieldBlock?.Invoke(entity);
            }

            public bool IsShieldBlock()
            {
                return _isShieldBlock?.Invoke(_block) ?? false;
            }

            public IMyTerminalBlock GetClosestShield(Vector3D pos)
            {
                return _getClosestShield?.Invoke(pos);
            }

            public double GetDistanceToShield(Vector3D pos)
            {
                return _getDistanceToShield?.Invoke(_block, pos) ?? -1;
            }

            public Vector3D? GetClosestShieldPoint(Vector3D pos)
            {
                return _getClosestShieldPoint?.Invoke(_block, pos);
            }
        }

        public class Profiler
        {
            public double AverageMs => _averageMs;
            public double MaxMs { get; private set; }
            public double MinMs { get; private set; }

            private readonly double[] _history;
            private int _historyBufferIndex = 0;
            private double _averageMs = 0;

            private readonly IMyGridProgramRuntimeInfo _runtimeInfo;

            public Profiler(int historyLength, IMyGridProgramRuntimeInfo runtime)
            {
                _history = new double[historyLength];
                _runtimeInfo = runtime;

                _averageMs = _runtimeInfo.LastRunTimeMs;
                MaxMs = _runtimeInfo.LastRunTimeMs;
                MinMs = _runtimeInfo.LastRunTimeMs;
            }

            public void Run()
            {
                _averageMs -= _history[_historyBufferIndex] / _history.Length;

                double lastRunMs = _runtimeInfo.LastRunTimeMs;
                _averageMs += (_history[_historyBufferIndex] = lastRunMs) / _history.Length;

                if (lastRunMs > MaxMs)
                    MaxMs = lastRunMs;
                if (lastRunMs < MinMs)
                    MinMs = lastRunMs;

                _historyBufferIndex++;
                if (_historyBufferIndex >= _history.Length)
                {
                    _historyBufferIndex = 0;
                    // recompute average fully to eliminate drift from floating point error
                    _averageMs = _history.Average();

                    MaxMs = _runtimeInfo.LastRunTimeMs;
                    MinMs = _runtimeInfo.LastRunTimeMs;
                }
            }
        }
    }
}