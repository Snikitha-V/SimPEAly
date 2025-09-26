using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Opc.Ua;
using SimPEAly;

namespace SimPEAly
{
    public class OpcUaSimulator
    {
        private readonly Dictionary<string, BaseDataVariableState> _variables;
        private readonly Random _random = new Random();
        private readonly CancellationTokenSource _cancellationTokenSource;
        private Task? _simulationTask;

        public OpcUaSimulator(Dictionary<string, BaseDataVariableState> variables)
        {
            _variables = variables;
            _cancellationTokenSource = new CancellationTokenSource();
        }

        public void Start()
        {
            if (_simulationTask != null) return;
            
            _simulationTask = Task.Run(async () =>
            {
                Console.WriteLine("Starting simulation engine...");
                
                while (!_cancellationTokenSource.Token.IsCancellationRequested)
                {
                    try
                    {
                        foreach (var variable in _variables.Values)
                        {
                            SimulateValue(variable);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Simulation error: {ex.Message}");
                    }
                    
                    await Task.Delay(1000, _cancellationTokenSource.Token);
                }
            }, _cancellationTokenSource.Token);

            Console.WriteLine("Simulation engine started");
        }

        public void Stop()
        {
            _cancellationTokenSource.Cancel();
            try
            {
                _simulationTask?.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // Task was cancelled, this is expected
            }
            Console.WriteLine("Simulation engine stopped");
        }

        private void SimulateValue(BaseDataVariableState variable)
        {
            if (variable == null || variable.Value == null) return;

            // Get current value
            var value = variable.Value;

            // Simulate based on data type
            switch (value)
            {
                case double doubleVal:
                    // Add some random variation (-0.5 to +0.5)
                    var newVal = doubleVal + (_random.NextDouble() - 0.5);
                    variable.Value = new Variant(Math.Round(newVal, 2));
                    break;

                case float floatVal:
                    var newFloatVal = floatVal + ((float)_random.NextDouble() - 0.5f);
                    variable.Value = new Variant(Math.Round(newFloatVal, 2));
                    break;

                case int intVal:
                    // Random walk -1, 0, or +1
                    var newIntVal = intVal + _random.Next(-1, 2);
                    variable.Value = new Variant(newIntVal);
                    break;

                case bool boolVal:
                    // Flip boolean value occasionally (10% chance)
                    if (_random.NextDouble() < 0.1)
                    {
                        variable.Value = new Variant(!boolVal);
                    }
                    break;
            }
        }
    }
}