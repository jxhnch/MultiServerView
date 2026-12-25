/** Waiting time before each attempt to connect again after a lost connection. */
export const RETRY_SECONDS = [1, 2, 3, 5, 8, 12, 20, 30];

/** Errors that another attempt does not solve: wrong login, key missing or unreadable, server not trusted. */
export const needsPerson = (message: string) => /^(Authentication failed|WARNING: The host key|Unknown server|No SSH key|The SSH key|Server not found)/.test(message);
