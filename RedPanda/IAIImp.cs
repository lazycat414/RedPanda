using LazyCat.Core;

namespace RedPanda
{
    public interface IAIExpansion
    {
        string Newjob(string code, IEnumerable<(string k,string v)> kvs);

        Task<byte[]> GetFile(string filename, string subfolder, string type, CancellationToken cancellationToken = default);


        event Action<AIJobStatus> OnJobDone;

        public static IAIExpansion Instance = DI.Resolve<IAIExpansion>();
    }


}
