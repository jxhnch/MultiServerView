#include <fcntl.h>
#include <sys/mman.h>
#include <sys/stat.h>

static inline int msv_shm_open(const char *name, int flags, mode_t mode) {
    return shm_open(name, flags, mode);
}
