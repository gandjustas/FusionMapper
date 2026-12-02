using BenchmarkDotNet.Running;
using FusionMapper.Benchmarks;

BenchmarkRunner.Run<SimpleMappingBenchmark>();
BenchmarkRunner.Run<CollectionMappingBenchmark>();
BenchmarkRunner.Run<NestedMappingBenchmark>();
BenchmarkRunner.Run<ProjectionBenchmark>();