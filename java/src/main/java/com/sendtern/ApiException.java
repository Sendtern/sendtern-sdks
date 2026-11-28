package com.sendtern;

import java.io.IOException;

public final class ApiException extends IOException {
    private final int status;
    private final String code;
    private final String retryAfter;

    ApiException(int status, String code, String message, String retryAfter) {
        super(message);
        this.status = status;
        this.code = code;
        this.retryAfter = retryAfter;
    }

    public int status() { return status; }
    public String code() { return code; }
    public String retryAfter() { return retryAfter; }
}
