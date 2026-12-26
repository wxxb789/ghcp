namespace Ghcp.Platform;

public interface IProcessLiveness
{
    ProcessLivenessResult Probe(int pid);
}
