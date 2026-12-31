CREATE TABLE IF NOT EXISTS object_mailboxes (
    recipient CHAR(36) CHARACTER SET ascii PRIMARY KEY,
    host_id CHAR(36) CHARACTER SET ascii NOT NULL,
    refreshed DATETIME NOT NULL,
    INDEX (host_id),
    INDEX (refreshed)
) ENGINE=InnoDB;

CREATE TABLE IF NOT EXISTS object_mail (
    id BIGINT UNSIGNED AUTO_INCREMENT PRIMARY KEY,
    recipient CHAR(36) CHARACTER SET ascii NOT NULL,
    sent VARCHAR(20) CHARACTER SET ascii NOT NULL,
    sender VARCHAR(320) NOT NULL,
    subject MEDIUMTEXT NOT NULL,
    body MEDIUMTEXT NOT NULL,
    created DATETIME NOT NULL,
    INDEX (recipient, id),
    INDEX (created),
    FOREIGN KEY (recipient) REFERENCES object_mailboxes(recipient) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
