using ECommons.ExcelServices;

namespace Artisan;
public static class Extensions
{
    extension(Job job)
    {
        public Job Add(uint other)
        {
            return (Job)((uint)job + other);
        }
    }
}